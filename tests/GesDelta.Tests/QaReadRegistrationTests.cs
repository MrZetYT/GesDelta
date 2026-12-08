using GesDelta.Agents;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Options;
using GesDelta.Orchestrator;
using GesDelta.Storage;
using GesDelta.Tests.Fakes;
using GesDelta.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace GesDelta.Tests;

[TestFixture]
public class QaReadRegistrationTests
{
    [Test]
    public void AddQa_RegistersReaderPerScopeAndFormatterSingleton()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Changelog:GroupsPerPage"] = "3";
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddStorage("Host=localhost;Database=unused;Username=unused;Password=unused");
        builder.Services.AddSingleton<ILlmClient>(new FakeLlmClient());
        builder.Services.AddOptions<LlmOptions>();
        builder.Services.AddSingleton(sp => new LlmTraceStore(
            new LlmTraceOptions { Dir = Path.GetTempPath(), TraceLlm = false },
            sp.GetRequiredService<TimeProvider>()));
        builder.AddQa();
        using var host = builder.Build();
        using var first = host.Services.CreateScope();
        using var second = host.Services.CreateScope();
        var queries = first.ServiceProvider.GetRequiredService<IQaQueries>();
        Assert.That(queries, Is.TypeOf<PostgresQaQueries>());
        Assert.That(first.ServiceProvider.GetRequiredService<IQaQueries>(), Is.SameAs(queries));
        Assert.That(second.ServiceProvider.GetRequiredService<IQaQueries>(), Is.Not.SameAs(queries));
        Assert.That(first.ServiceProvider.GetRequiredService<QaAnswerFormatter>(),
            Is.SameAs(second.ServiceProvider.GetRequiredService<QaAnswerFormatter>()));
        var agent = first.ServiceProvider.GetRequiredService<QaAgent>();
        Assert.That(first.ServiceProvider.GetRequiredService<QaAgent>(), Is.SameAs(agent));
        Assert.That(second.ServiceProvider.GetRequiredService<QaAgent>(), Is.Not.SameAs(agent));
        Assert.That(host.Services.GetRequiredService<IOptions<ChangelogOptions>>().Value.GroupsPerPage, Is.EqualTo(3));
    }
}
