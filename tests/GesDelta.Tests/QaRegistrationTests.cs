using GesDelta.Core.Interfaces;
using GesDelta.Core.Options;
using GesDelta.Orchestrator;
using GesDelta.Tests.Fakes;
using GesDelta.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace GesDelta.Tests;

[TestFixture]
public class QaRegistrationTests
{
    [Test]
    public void AddQa_ResolvesScopedParserAndReusesSharedTraceStore()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<ILlmClient>(new FakeLlmClient());
        builder.Services.AddOptions<LlmOptions>();
        builder.Services.AddSingleton(sp => new LlmTraceStore(
            new LlmTraceOptions { Dir = Path.GetTempPath(), TraceLlm = false },
            sp.GetRequiredService<TimeProvider>()));
        builder.AddQa();
        using var host = builder.Build();
        using var first = host.Services.CreateScope();
        using var second = host.Services.CreateScope();
        var parser = first.ServiceProvider.GetRequiredService<IQaQuestionParser>();
        Assert.That(first.ServiceProvider.GetRequiredService<IQaQuestionParser>(), Is.SameAs(parser));
        Assert.That(second.ServiceProvider.GetRequiredService<IQaQuestionParser>(), Is.Not.SameAs(parser));
        Assert.That(first.ServiceProvider.GetRequiredService<IQaTraceStore>(), Is.SameAs(host.Services.GetRequiredService<LlmTraceStore>()));
        Assert.That(host.Services.GetRequiredService<IOptions<QaOptions>>().Value.IsValid(), Is.True);
    }
}
