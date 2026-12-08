using GesDelta.Agents;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Options;
using GesDelta.Tools;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GesDelta.Orchestrator;

public static class QaRegistrationExtensions
{
    public static IHostApplicationBuilder AddQa(this IHostApplicationBuilder builder)
    {
        builder.Services.AddOptions<QaOptions>()
            .Bind(builder.Configuration.GetSection("Qa"))
            .Validate(o => o.IsValid(), "Invalid QA options.")
            .ValidateOnStart();
        builder.Services.AddSingleton<IQaOutputContract, QaOutputContract>();
        builder.Services.AddSingleton<IQaTraceStore>(sp => sp.GetRequiredService<LlmTraceStore>());
        builder.Services.AddScoped<IQaQuestionParser>(sp =>
        {
            var qa = sp.GetRequiredService<IOptions<QaOptions>>().Value;
            var llm = sp.GetRequiredService<IOptions<LlmOptions>>().Value;
            return new QaQuestionParser(sp.GetRequiredService<ILlmClient>(),
                sp.GetRequiredService<IQaOutputContract>(), sp.GetRequiredService<IQaTraceStore>(),
                qa.Llm.ToProfile(llm.Profiles.QaParse), qa.MaxTerms,
                sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<QaQuestionParser>>());
        });
        return builder;
    }
}
