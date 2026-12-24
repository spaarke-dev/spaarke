using System.Diagnostics;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;
using Xunit.Abstractions;
using static Spaarke.DurableHost.Trial.Tests.StandInBff;

namespace Spaarke.DurableHost.Trial.Tests;

/// <summary>The host as its own process, killed (not stopped) in the middle of a run. Needs the emulator: the state must outlive the host.</summary>
[Trait("Backend", "Emulator"), Collection("emulator")]
public sealed class KillTests(ITestOutputHelper output)
{
    /// <summary>The second case is down for three times the step time-out, with answers queued: finished documents must not be written off.</summary>
    [Theory]
    [InlineData(60, 1, new[] { 60, 150, 240 })]
    [InlineData(4, 12, new[] { 150 })]
    public async Task A_killed_host_resumes_and_no_document_is_lost_or_counted_twice(int timeoutSeconds, int downSeconds, int[] killAt)
    {
        var bff = new StandInBff(Scenarios.Bulk(300, m => [new(150, m.Branch == Scenarios.Doc(200) ? Ended(m, OutcomeKind.Held, "Acme NDA") : Ended(m))]));
        _log.Clear();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:5601");
        await using var app = builder.Build();
        app.MapPost("/steps", (StepMessage m) => bff.SendStepAsync(m));
        app.MapPost("/notices", (RunNotice n) => bff.SendNoticeAsync(n));
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5602"), Timeout = TimeSpan.FromSeconds(10) };
        bff.Deliver = async (run, s) =>
        {
            using var response = await http.PostAsJsonAsync($"/signal/{run}", s);
            return (int)response.StatusCode < 500 ? response.IsSuccessStatusCode : throw new HttpRequestException("host error");
        };
        var run = Scenarios.BulkReview(cap: 20, timeoutSeconds);
        var kills = 0;
        var host = await StartHostAsync(http);
        try
        {
            (await http.PostAsJsonAsync("/start", run)).EnsureSuccessStatusCode();
            foreach (var at in killAt)
            {
                await UntilAsync(() => bff.Steps.Count >= at);
                Assert.Empty(bff.Notices);
                host.Kill(entireProcessTree: true);
                await host.WaitForExitAsync();
                kills++;
                await Task.Delay(downSeconds * 1000);   // answers sent now find no host
                host.Dispose();
                host = await StartHostAsync(http);
            }

            await UntilAsync(() => !bff.Notices.IsEmpty);
        }
        finally
        {
            if (!host.HasExited)
            {
                host.Kill(entireProcessTree: true);
            }
        }

        var end = bff.Notices.First();
        output.WriteLine($"KILLS {kills}; steps sent {bff.Steps.Count}; repeats stopped by the queue {bff.Repeats}; notices {bff.Notices.Count}; most open {bff.MaxOpen}");
        Assert.Equal(killAt.Length, kills);
        Assert.Equal(RunStatus.Completed, end.Status);
        Assert.Equal(299, end.BranchesCompleted);
        Assert.Equal([new(Scenarios.Doc(200), "refused_not_a_code")], end.NotCompleted);
        Assert.Equal(Scenarios.Docs(300), bff.Steps.Where(s => s.Step == "review").Select(s => s.Branch).Order());
        Assert.Single(bff.Steps, s => s.Step == "join");
        Assert.True(bff.MaxOpen <= 20);
        var log = string.Join('\n', _log);
        Assert.Contains(Scenarios.Doc(200), log);   // control: the scan reads the host's real log
        Assert.DoesNotContain("Acme", log, StringComparison.OrdinalIgnoreCase);
    }

    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _log = new();

    private async Task<Process> StartHostAsync(HttpClient http)
    {
        var start = new ProcessStartInfo("dotnet") { ArgumentList = { typeof(RunOrchestrator).Assembly.Location }, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["SCHEDULER"] = Backends.Scheduler;
        start.Environment["BFF_URL"] = "http://127.0.0.1:5601";
        start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:5602";
        var process = Process.Start(start)!;
        process.OutputDataReceived += (_, e) => _log.Enqueue(e.Data ?? "");
        process.ErrorDataReceived += (_, e) => _log.Enqueue(e.Data ?? "");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        for (var i = 0; i < 100; i++)
        {
            try
            {
                if ((await http.GetAsync("/healthz")).IsSuccessStatusCode)
                {
                    return process;
                }
            }
            catch (HttpRequestException)
            {
                await Task.Delay(200);
            }
        }

        throw new InvalidOperationException("The host did not start");
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 1200 && !condition(); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(condition(), "The expected state was not reached in 60 seconds");
    }
}
