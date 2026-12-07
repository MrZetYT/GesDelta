using GesDelta.Core.Models;

namespace GesDelta.Core.Interfaces;

public interface IRunPipeline
{
    Task<RunResult> ExecuteAsync(RunContext context, CancellationToken ct);
}