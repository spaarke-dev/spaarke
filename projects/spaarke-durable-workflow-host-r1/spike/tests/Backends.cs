using System.Collections.Concurrent;
using Microsoft.DurableTask.Client;
using Microsoft.DurableTask.Client.AzureManaged;
using Microsoft.DurableTask.Testing;
using Microsoft.DurableTask.Worker;
using Microsoft.DurableTask.Worker.AzureManaged;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Spaarke.DurableHost.Trial.Tests;

public sealed class LogCapture : ILoggerProvider, ILogger
{
    public ConcurrentQueue<string> Lines { get; } = new();
    public ILogger CreateLogger(string categoryName) => this;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel l, EventId e, TState state, Exception? ex, Func<TState, Exception?, string> f) => Lines.Enqueue($"{l} {f(state, ex)} {ex}");
    public void Dispose() { }
}

public sealed class RunningHost(DurableTaskClient client, LogCapture logs, IAsyncDisposable owner) : IAsyncDisposable
{
    public DurableTaskClient Client { get; } = client;
    public LogCapture Logs { get; } = logs;
    public Ingress Ingress { get; } = new(client, LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Debug).AddProvider(logs)).CreateLogger<Ingress>());
    public ValueTask DisposeAsync() => owner.DisposeAsync();
}

public static class Backends
{
    public static string Scheduler => Environment.GetEnvironmentVariable("SCHEDULER")
        ?? throw new InvalidOperationException("The emulator tests need SCHEDULER (they run in the trial workflow)");

    public static async Task<RunningHost> InProcessAsync(StandInBff bff)
    {
        var logs = new LogCapture();
        var host = await DurableTaskTestHost.StartAsync(HostTasks.Register, new DurableTaskTestHostOptions
        {
            LoggerFactory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Debug).AddProvider(logs)),
            ConfigureServices = s => s.AddSingleton<IBffQueue>(bff),
        });
        return Connect(host.Client, logs, host, bff);
    }

    public static async Task<RunningHost> EmulatorAsync(StandInBff bff)
    {
        var logs = new LogCapture();
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders().SetMinimumLevel(LogLevel.Debug).AddProvider(logs);
        builder.Services.AddSingleton<IBffQueue>(bff);
        builder.Services.AddDurableTaskWorker(b => { b.AddTasks(HostTasks.Register); b.UseDurableTaskScheduler(Scheduler); });
        builder.Services.AddDurableTaskClient(b => b.UseDurableTaskScheduler(Scheduler));
        var host = builder.Build();
        await host.StartAsync();
        return Connect(host.Services.GetRequiredService<DurableTaskClient>(), logs, new Stopper(host), bff);
    }

    private static RunningHost Connect(DurableTaskClient client, LogCapture logs, IAsyncDisposable owner, StandInBff bff)
    {
        var running = new RunningHost(client, logs, owner);
        bff.Deliver = running.Ingress.SignalAsync;
        return running;
    }

    private sealed class Stopper(IHost host) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await host.StopAsync();
            host.Dispose();
        }
    }
}
