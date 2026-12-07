using System.Text.Json;
using GesDelta.Core.Enums;

namespace GesDelta.Core.Models;

public sealed class RunStats
{
    public int Checked { get; private set; }
    public int New { get; private set; }
    public int Updated { get; private set; }
    public int Noise { get; private set; }
    public int Unchanged { get; private set; }
    public int Failed { get; private set; }
    public int OverBudget { get; private set; }
    public int AnalysisFailed { get; set; }
    public int AnalyzerCalls { get; set; }
    public int Done { get; set; }
    public int Skipped { get; set; }
    public int ConfirmOnly { get; set; }
    public int Pending { get; set; }
    public bool LlmFallback { get; set; }
    public string? LlmModelUsed { get; set; }
    public string? FallbackReason { get; set; }
    public int PromptVersion { get; set; }
    public int DescriptionOverLimit { get; set; }

    public void RecordSource(SourceCollectReport report)
    {
        Checked += report.Fetched;
        Failed += report.ParseFailed + (report.FetchOk ? 0 : 1);
    }

    public void RecordDetection(DetectionVerdict verdict)
    {
        switch (verdict)
        {
            case DetectionVerdict.New: New++; break;
            case DetectionVerdict.Updated: Updated++; break;
            case DetectionVerdict.Noise: Noise++; break;
            case DetectionVerdict.Unchanged: Unchanged++; break;
            case DetectionVerdict.ParseError: Failed++; break;
            case DetectionVerdict.OverBudget: OverBudget++; break;
            default:
                throw new ArgumentOutOfRangeException(nameof(verdict));
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonSerializerOptions.Web);
}
