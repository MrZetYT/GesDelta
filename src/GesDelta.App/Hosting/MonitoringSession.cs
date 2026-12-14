using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Orchestrator;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GesDelta.App.Hosting;

public sealed class MonitoringSession(string[] args) : IMonitoringSession
{
    private IHost? _host;
    public long TopicId { get; private set; }
    public event Action<RunProgress>? Progress;

    // Host startup (including migrations and recovery) must not capture the UI context.
    public Task StartAsync(CancellationToken ct) => Task.Run(async () =>
    {
        if (_host is not null)
            throw new InvalidOperationException("The desktop host is already initialized.");

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
            ApplicationName = typeof(MonitoringSession).Assembly.GetName().Name
        });

        TopicId = builder.Configuration.GetValue<long>("Monitoring:TopicId");
        if (TopicId <= 0)
            throw new InvalidOperationException("Set Monitoring:TopicId to an existing positive topic ID.");

        builder.AddMonitoring();
        // Registration order matters: migrate first, recover and start Scheduler second.
        builder.AddScheduler(TopicId, PublishProgress);
        _host = builder.Build();
        try
        {
            await _host.StartAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogFailure(_host.Services, "Host startup", ex);
            throw;
        }
    }, ct);

    public Task<MonitoringStatus> GetStatusAsync(CancellationToken ct) =>
        WithFacadeAsync((service, token) => service.GetStatusAsync(TopicId, token), ct);

    public Task<RunResult> RunNowAsync(CancellationToken ct) =>
        WithFacadeAsync(async (service, token) =>
        {
            service.Progress += PublishProgress;
            try
            {
                return await service.RunNowAsync(TopicId, token).ConfigureAwait(false);
            }
            finally
            {
                service.Progress -= PublishProgress;
            }
        }, ct);

    public Task<DescriptionSnapshot> GetDescriptionAsync(CancellationToken ct) =>
        WithFacadeAsync((service, token) => service.GetDescriptionAsync(TopicId, token), ct);

    public Task<QaAnswer> AskAsync(string question, CancellationToken ct) =>
        WithFacadeAsync((service, token) => service.AskAsync(TopicId, question, token), ct);

    public Task<QaAnswer> GetChangesSinceLastRunAsync(CancellationToken ct) =>
        WithFacadeAsync((service, token) => service.GetChangesSinceLastRunAsync(TopicId, token), ct);

    // Each operation gets its own facade and DbContext. Never hold a scope for a window.
    private Task<T> WithFacadeAsync<T>(
        Func<IMonitoringService, CancellationToken, Task<T>> action, CancellationToken ct) =>
        Task.Run(async () =>
        {
            var host = _host ?? throw new InvalidOperationException("The desktop host is not initialized.");
            await using var scope = host.Services.CreateAsyncScope();
            try
            {
                var service = scope.ServiceProvider.GetRequiredService<IMonitoringService>();
                return await action(service, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogFailure(host.Services, "Facade operation", ex);
                throw;
            }
        }, ct);

    public Task StopAsync() => Task.Run(async () =>
    {
        var host = Interlocked.Exchange(ref _host, null);
        if (host is null)
            return;

        try
        {
            // Do not pass the already cancelled UI token: hosted services need time to stop.
            await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogFailure(host.Services, "Host shutdown", ex);
            throw;
        }
        finally
        {
            if (host is IAsyncDisposable asyncDisposable)
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
            else
                host.Dispose();
        }
    });

    private void PublishProgress(RunProgress progress) => Progress?.Invoke(progress);

    private static void LogFailure(IServiceProvider services, string operation, Exception error)
    {
        // The UI shows a generic actionable message. Avoid logging secrets from configuration.
        services.GetService<ILogger<MonitoringSession>>()?.LogError(
            "Desktop {Operation} failed: {ExceptionType}", operation, error.GetType().Name);
    }
}
