using System.Data;
using GesDelta.Core.Enums;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace GesDelta.Storage;

// Scoped, like GesDeltaDbContext. The caller must use an independent scope per QA
// operation; do not share a DbContext between QA and a concurrent Run.
public sealed class PostgresQaQueries : IQaQueries
{
    private readonly GesDeltaDbContext _db;
    private readonly TimeProvider _time;
    private readonly int _maxListItems;
    private readonly int _groupsPerPage;

    public PostgresQaQueries(GesDeltaDbContext db, TimeProvider time,
        int maxListItems = 10, int groupsPerPage = 20)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxListItems, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxListItems, 10);
        ArgumentOutOfRangeException.ThrowIfLessThan(groupsPerPage, 1);
        ArgumentOutOfRangeException.ThrowIfEqual(groupsPerPage, int.MaxValue);
        _db = db;
        _time = time;
        _maxListItems = maxListItems;
        _groupsPerPage = groupsPerPage;
    }

    private const string LatestDoneSql = """
        SELECT max(c.done_at)
        FROM changes c JOIN runs r ON r.id = c.run_id
        WHERE r.topic_id = @topicId AND c.status = 'Done'
        """;

    private const string LastRunSql = """
        SELECT status, started_at, finished_at FROM runs
        WHERE topic_id = @topicId AND status IN ('Succeeded', 'NoChanges', 'Failed')
        ORDER BY started_at DESC, id DESC LIMIT 1
        """;

    private const string ChangesSql = """
        SELECT c.id, c.done_at, c.kind, c.summary, m.title, m.url,
               COUNT(*) OVER() AS total
        FROM changes c
        JOIN runs r ON r.id = c.run_id
        JOIN materials m ON m.id = c.material_id
        JOIN snapshots s ON s.id = c.new_snapshot_id
        WHERE r.topic_id = @topicId AND c.status = 'Done' AND c.done_at IS NOT NULL
        """;

    private const string TermsFilter = """
         AND (c.summary ILIKE ANY(@patterns)
              OR m.title ILIKE ANY(@patterns)
              OR to_tsvector('simple', s.clean_text) @@ websearch_to_tsquery('simple', @tsQuery))
        """;

    private const string FirstSql = """
        SELECT s.id, m.title, m.url, s.fetched_at, m.published_at
        FROM snapshots s
        JOIN materials m ON m.id = s.material_id
        JOIN sources src ON src.id = m.source_id
        WHERE src.topic_id = @topicId
          AND to_tsvector('simple', s.clean_text) @@ websearch_to_tsquery('simple', @tsQuery)
        ORDER BY s.run_id, COALESCE(m.published_at, s.fetched_at), s.id
        LIMIT 1
        """;

    private const string ChangelogSql = """
        WITH page AS (
            SELECT DISTINCT c.done_at
            FROM changes c JOIN runs r ON r.id = c.run_id
            WHERE r.topic_id = @topicId AND c.status = 'Done' AND c.done_at IS NOT NULL
              AND (@before IS NULL OR c.done_at < @before)
            ORDER BY c.done_at DESC LIMIT @groups
        )
        SELECT c.id, c.done_at, c.kind, c.summary, m.title, m.url
        FROM changes c
        JOIN runs r ON r.id = c.run_id
        JOIN materials m ON m.id = c.material_id
        JOIN page p ON p.done_at = c.done_at
        WHERE r.topic_id = @topicId AND c.status = 'Done'
        ORDER BY c.done_at DESC, c.id
        """;

    public Task<QaChangesResult> WhatChangedAsync(long topicId, QaDateRange? period,
        IReadOnlyList<string> terms, CancellationToken ct)
    {
        var termCopy = terms.ToArray();
        var search = QaSearchTerms.Build(termCopy);
        var range = period is null ? null : QaUtcRange.FromLocal(period, _time.LocalTimeZone);
        return ReadOnlyAsync(async (conn, tx) =>
        {
            // This is the latest commit for the whole topic, before any search filter.
            DateTime? latest;
            await using (var cmd = Command(conn, tx, LatestDoneSql, topicId))
            {
                var value = await cmd.ExecuteScalarAsync(ct);
                latest = value is DateTime date ? date : null;
            }
            QaLastRun? lastRun = null;
            await using (var cmd = Command(conn, tx, LastRunSql, topicId))
            await using (var reader = await cmd.ExecuteReaderAsync(ct))
            {
                if (await reader.ReadAsync(ct))
                    lastRun = new QaLastRun(Enum.Parse<RunStatus>(reader.GetString(0)),
                        reader.GetDateTime(1), NullableDate(reader, 2));
            }

            var items = new List<QaChangeItem>();
            long total = 0;
            if (range is not null || latest is not null)
            {
                // Only fixed SQL fragments are concatenated; all data are bound.
                var sql = ChangesSql + (range is null
                    ? " AND c.done_at = @lastDone"
                    : " AND c.done_at >= @from AND c.done_at < @toExclusive")
                    + (termCopy.Length == 0 ? "" : TermsFilter)
                    + " ORDER BY c.done_at DESC, c.id LIMIT @limit";
                await using var cmd = Command(conn, tx, sql, topicId);
                if (range is null)
                    cmd.Parameters.AddWithValue("lastDone", NpgsqlDbType.TimestampTz, latest!.Value);
                else
                {
                    cmd.Parameters.AddWithValue("from", NpgsqlDbType.TimestampTz, range.FromUtc);
                    cmd.Parameters.AddWithValue("toExclusive", NpgsqlDbType.TimestampTz, range.ToExclusiveUtc);
                }
                if (termCopy.Length > 0)
                {
                    cmd.Parameters.AddWithValue("patterns", NpgsqlDbType.Array | NpgsqlDbType.Text, search.Patterns);
                    cmd.Parameters.AddWithValue("tsQuery", NpgsqlDbType.Text, search.TsQuery);
                }
                cmd.Parameters.AddWithValue("limit", NpgsqlDbType.Integer, _maxListItems);
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    items.Add(ReadChange(reader));
                    total = reader.GetInt64(6);
                }
            }
            return new QaChangesResult(period, termCopy, latest, lastRun, total, items.ToArray());
        }, ct);
    }

    public Task<QaFirstOccurrence?> WhenFirstAsync(long topicId,
        IReadOnlyList<string> terms, CancellationToken ct)
    {
        var search = QaSearchTerms.Build(terms);
        if (terms.Count == 0)
            throw new ArgumentException("WhenFirst requires a search term.", nameof(terms));
        return ReadOnlyAsync<QaFirstOccurrence?>(async (conn, tx) =>
        {
            await using var cmd = Command(conn, tx, FirstSql, topicId);
            cmd.Parameters.AddWithValue("tsQuery", NpgsqlDbType.Text, search.TsQuery);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;
            return new QaFirstOccurrence(reader.GetInt64(0), reader.GetString(1),
                reader.GetString(2), reader.GetDateTime(3), NullableDate(reader, 4));
        }, ct);
    }

    public Task<QaChangelogPage> GetChangelogAsync(long topicId, DateTime? beforeUtc,
        CancellationToken ct)
    {
        if (beforeUtc is { Kind: not DateTimeKind.Utc })
            throw new ArgumentException("Changelog cursor must be UTC.", nameof(beforeUtc));
        return ReadOnlyAsync(async (conn, tx) =>
        {
            await using var cmd = Command(conn, tx, ChangelogSql, topicId);
            cmd.Parameters.AddWithValue("before", NpgsqlDbType.TimestampTz, (object?)beforeUtc ?? DBNull.Value);
            // One extra group determines whether a next page exists.
            cmd.Parameters.AddWithValue("groups", NpgsqlDbType.Integer, _groupsPerPage + 1);
            var items = new List<QaChangeItem>();
            await using (var reader = await cmd.ExecuteReaderAsync(ct))
                while (await reader.ReadAsync(ct)) items.Add(ReadChange(reader));
            var groups = items.GroupBy(i => i.DoneAtUtc).Take(_groupsPerPage + 1)
                .Select(g => new QaChangelogGroup(g.Key, g.ToArray())).ToArray();
            var page = groups.Take(_groupsPerPage).ToArray();
            return new QaChangelogPage(page, groups.Length > _groupsPerPage
                ? page[^1].DoneAtUtc : null);
        }, ct);
    }

    private async Task<T> ReadOnlyAsync<T>(Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> read,
        CancellationToken ct)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var conn = (NpgsqlConnection)_db.Database.GetDbConnection();
        var tx = (NpgsqlTransaction)transaction.GetDbTransaction();
        // Must be the first command before the first SELECT in the transaction.
        await using (var cmd = new NpgsqlCommand("SET TRANSACTION READ ONLY", conn, tx))
            await cmd.ExecuteNonQueryAsync(ct);
        var result = await read(conn, tx);
        await transaction.CommitAsync(ct);
        return result;
    }

    private static NpgsqlCommand Command(NpgsqlConnection conn, NpgsqlTransaction tx,
        string sql, long topicId)
    {
        var command = new NpgsqlCommand(sql, conn, tx);
        command.Parameters.AddWithValue("topicId", NpgsqlDbType.Bigint, topicId);
        return command;
    }

    private static DateTime? NullableDate(NpgsqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : reader.GetDateTime(index);

    private static QaChangeItem ReadChange(NpgsqlDataReader reader) => new(
        reader.GetInt64(0), reader.GetDateTime(1), Enum.Parse<ChangeKind>(reader.GetString(2)),
        reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetString(4), reader.GetString(5));
}
