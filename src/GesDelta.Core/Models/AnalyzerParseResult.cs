namespace GesDelta.Core.Models;

public sealed record AnalyzerParseResult
{
    public AnalyzerResponse? Response { get; }
    public AnalyzerRejection? Rejection { get; }
    public string? Error { get; }

    public bool IsSuccess => Response is not null;

    private AnalyzerParseResult(
        AnalyzerResponse? response,
        AnalyzerRejection? rejection,
        string? error)
    {
        Response = response;
        Rejection = rejection;
        Error = error;
    }

    public static AnalyzerParseResult Success(
        AnalyzerResponse response) =>
        new(response, null, null);

    public static AnalyzerParseResult Rejected(
        AnalyzerRejection rejection) =>
        new(null, rejection, null);

    public static AnalyzerParseResult Invalid(
        string error) =>
        new(null, null, error);
}