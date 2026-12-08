using GesDelta.Agents;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Options;
using GesDelta.Tools;
using GesDelta.Storage;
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
        builder.Services.AddOptions<ChangelogOptions>()
            .Bind(builder.Configuration.GetSection("Changelog"))
            .Validate(o => o.IsValid(), "Invalid Changelog options.")
            .ValidateOnStart();
        builder.Services.AddScoped<IQaQueries>(sp => new PostgresQaQueries(
            sp.GetRequiredService<GesDeltaDbContext>(), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<IOptions<QaOptions>>().Value.MaxListItems,
            sp.GetRequiredService<IOptions<ChangelogOptions>>().Value.GroupsPerPage));
        builder.Services.AddSingleton<QaAnswerFormatter>();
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
        builder.Services.AddScoped(sp => new QaAgent(
            () => sp.GetRequiredService<IQaQuestionParser>(),
            sp.GetRequiredService<IQaQueries>(), sp.GetRequiredService<QaAnswerFormatter>(),
            sp.GetRequiredService<ILogger<QaAgent>>()));
        return builder;
    }
}
