using GesDelta.Agents;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using GesDelta.Tools;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace GesDelta.Orchestrator;

public static class AnalysisRegistrationExtensions
{
    public static IHostApplicationBuilder AddAnalysis(
        this IHostApplicationBuilder builder)
    {
        builder.Services.Configure<CriticOptions>(
            builder.Configuration.GetSection("Critic"));

        builder.Services.Configure<DescriptionOptions>(
            builder.Configuration.GetSection("Description"));

        builder.Services.Configure<LlmTraceOptions>(
            builder.Configuration.GetSection("Logging"));

        builder.Services.AddSingleton<
            IAnalyzerOutputContract, AnalyzerOutputContract>();

        builder.Services.AddScoped<IAnalyzer>(sp =>
        {
            var configuration =
                sp.GetRequiredService<IConfiguration>();

            var profile = new LlmProfile(
                configuration.GetValue("Llm:Profiles:Analyzer:Temperature", 0.2),
                configuration.GetValue("Llm:Profiles:Analyzer:MaxOutputTokens", 2000),
                configuration.GetValue("Orchestration:Llm:CallTimeoutSec", 120));

            return new Analyzer(
                sp.GetRequiredService<ILlmClient>(),
                sp.GetRequiredService<IAnalyzerOutputContract>(),
                profile,
                configuration.GetValue("Analyzer:MaxTextChars", 24000),
                configuration.GetValue("Analyzer:DescriptionMaxChars", 16000));
        });

        builder.Services.AddScoped<ICritic>(sp =>
            new Critic(
                sp.GetRequiredService<IOptions<CriticOptions>>().Value,
                sp.GetRequiredService<IOptions<DescriptionOptions>>().Value));

        builder.Services.AddScoped<
            IDescriptionWriter, DescriptionWriter>();

        builder.Services.AddSingleton(sp =>
        {
            var configuration =
                sp.GetRequiredService<IConfiguration>();

            var root = configuration["Storage:RootDir"]
                ?? Path.Combine(
                    Environment.GetFolderPath(
                        Environment.SpecialFolder.LocalApplicationData),
                    "GesDelta");

            return new DescriptionFileStore(
                Environment.ExpandEnvironmentVariables(root));
        });

        builder.Services.AddSingleton(sp =>
            new LlmTraceStore(
                sp.GetRequiredService<IOptions<LlmTraceOptions>>().Value,
                sp.GetRequiredService<TimeProvider>()));

        builder.Services.AddScoped<DescriptionCommitter>();
        builder.Services.AddScoped<DescriptionReader>();
        builder.Services.AddScoped<SingleChangeAnalyzer>();
        builder.Services.AddScoped<ChangeProcessor>();
        builder.Services.AddScoped<IRunPipeline, FixedRunPipeline>();

        return builder;
    }
}
