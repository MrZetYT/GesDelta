using GesDelta.Core.Models;

namespace GesDelta.Core.Interfaces;

public interface ICritic
{
    CriticResult Validate(AnalyzerAttemptResult attempt);
}