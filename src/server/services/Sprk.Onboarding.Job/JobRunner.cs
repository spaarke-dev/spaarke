using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;

namespace Sprk.Onboarding.Job;

/// <summary>Process exit codes (project constraint): 0 success, 1 stage or start failure, 2 usage error.</summary>
public static class JobExitCodes
{
    public const int Success = 0;
    public const int Failure = 1;
    public const int Usage = 2;
}

/// <summary>
/// Runs one onboarding stage and returns the process exit code. Not a long-running host: it starts the generic
/// host (so options validate and telemetry starts), runs the stage once and stops the host (which flushes telemetry).
/// Logs carry the stage name, batch id, correlation id, durations, refusal codes and exception type names only (ADR-015, NFR-07):
/// an exception message from a stage is never logged here, because a stage may have built it from customer values.
/// </summary>
internal static class JobRunner
{
    private const string LogCategory = "Sprk.Onboarding.Job";

    /// <param name="args">The command-line arguments.</param>
    /// <param name="configureServices">Test seam: extra registrations after the job module (a stage under test).</param>
    /// <param name="configurationOverrides">Test seam: values that win over the environment.</param>
    /// <param name="stderr">Where usage errors are written; defaults to <see cref="Console.Error"/>.</param>
    public static async Task<int> RunAsync(
        string[] args,
        Action<IServiceCollection>? configureServices = null,
        IEnumerable<KeyValuePair<string, string?>>? configurationOverrides = null,
        TextWriter? stderr = null)
    {
        stderr ??= Console.Error;

        if (!JobArguments.TryParse(args, out var invocation, out var usageError))
        {
            await stderr.WriteLineAsync($"{usageError} {JobArguments.Usage}");
            return JobExitCodes.Usage;
        }

        var builder = Host.CreateApplicationBuilder();
        if (configurationOverrides is not null)
        {
            builder.Configuration.AddInMemoryCollection(configurationOverrides);
        }

        builder.Services.AddSingleton(invocation!);
        builder.Services.AddOnboardingJob(builder.Configuration);
        configureServices?.Invoke(builder.Services);

        using var host = builder.Build();
        var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger(LogCategory);
        var correlationId = invocation!.CorrelationId;
        using var scope = logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId });

        // The dispatcher reads stage NAMES only (it builds no stage), so a duplicated or unknown name fails before anything
        // else happens, whatever a stage depends on. The table descriptors are read and checked here too (task 030): one that does not
        // fit stops every run at start, never a load part-way.
        StageDispatcher dispatcher;
        try
        {
            dispatcher = host.Services.GetRequiredService<StageDispatcher>();
            _ = host.Services.GetRequiredService<TableDescriptorRegistry>();
        }
        catch (InvalidOperationException ex)
        {
            // The message names the duplicate stage only (StageDispatcher builds it from type and stage names), or the descriptor files
            // and the reasons (TableDescriptorRegistry); neither holds a customer value.
            logger.LogError("Job cannot start. CorrelationId={CorrelationId} Reason={Reason}", correlationId, ex.Message);
            return JobExitCodes.Failure;
        }

        if (!dispatcher.Contains(invocation.Stage))
        {
            logger.LogError(
                "Unknown stage. Stage={Stage} Known={KnownStages} CorrelationId={CorrelationId}",
                invocation.Stage, string.Join(',', dispatcher.Names), correlationId);
            await stderr.WriteLineAsync($"Unknown stage '{invocation.Stage}'. Known stages: {string.Join(", ", dispatcher.Names)}. {JobArguments.Usage}");
            return JobExitCodes.Usage;
        }

        try
        {
            // Starts hosted services and runs ValidateOnStart: invalid options stop the job before any stage runs.
            await host.StartAsync();
        }
        catch (Exception ex) when (TryGetOptionsFailures(ex, out var failures))
        {
            // Failure messages name the option, never its value. Several options classes (the job's, the staging store's) each
            // validate on start: the host reports them together as an AggregateException.
            logger.LogError(
                "Job configuration is invalid. Failures={Failures} CorrelationId={CorrelationId}",
                string.Join(" | ", failures), correlationId);
            return JobExitCodes.Failure;
        }
        catch (Exception ex)
        {
            logger.LogError("Job failed to start. ExceptionType={ExceptionType} CorrelationId={CorrelationId}",
                ex.GetType().Name, correlationId);
            return JobExitCodes.Failure;
        }

        var exitCode = JobExitCodes.Failure;
        var stopwatch = Stopwatch.StartNew();
        try
        {
            // Only the named stage is built, and only now: its dependencies (Dataverse, the credential) are resolved after the
            // options validated. A stage that cannot be built is a job failure (exit 1) with its exception TYPE logged, never
            // an unhandled exception (exit 134, no log line). The message is not logged (it may name configuration values).
            IOnboardingStage stage;
            try
            {
                stage = dispatcher.Resolve(invocation.Stage);
            }
            catch (Exception ex)
            {
                logger.LogError(
                    "Stage could not be created. Stage={Stage} BatchId={BatchId} CorrelationId={CorrelationId} ExitCode={ExitCode} ExceptionType={ExceptionType}",
                    invocation.Stage, invocation.BatchId, correlationId, JobExitCodes.Failure, ex.GetType().Name);
                return JobExitCodes.Failure;
            }

            var options = host.Services.GetRequiredService<IOptions<OnboardingJobOptions>>().Value;
            logger.LogInformation(
                "Onboarding job starting. Stage={Stage} BatchId={BatchId} CorrelationId={CorrelationId} Telemetry={Telemetry}",
                invocation.Stage, invocation.BatchId, correlationId,
                OnboardingJobModule.IsTelemetryConfigured(host.Services.GetRequiredService<IConfiguration>()));

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(
                host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping);
            cts.CancelAfter(TimeSpan.FromMinutes(options.StageTimeoutMinutes));

            await stage.RunAsync(invocation.BatchId, cts.Token);
            exitCode = JobExitCodes.Success;
            logger.LogInformation(
                "Onboarding job finished. Stage={Stage} BatchId={BatchId} CorrelationId={CorrelationId} ExitCode={ExitCode} DurationMs={DurationMs}",
                invocation.Stage, invocation.BatchId, correlationId, exitCode, stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            logger.LogError(
                "Onboarding job cancelled or timed out. Stage={Stage} BatchId={BatchId} CorrelationId={CorrelationId} ExitCode={ExitCode} DurationMs={DurationMs}",
                invocation.Stage, invocation.BatchId, correlationId, exitCode, stopwatch.ElapsedMilliseconds);
        }
        catch (StageRefusedException ex)
        {
            logger.LogError(
                "Onboarding job refused. Stage={Stage} BatchId={BatchId} CorrelationId={CorrelationId} ExitCode={ExitCode} Code={Code} DurationMs={DurationMs}",
                invocation.Stage, invocation.BatchId, correlationId, exitCode, ex.Code, stopwatch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            logger.LogError(
                "Onboarding job failed. Stage={Stage} BatchId={BatchId} CorrelationId={CorrelationId} ExitCode={ExitCode} ExceptionType={ExceptionType} DurationMs={DurationMs}",
                invocation.Stage, invocation.BatchId, correlationId, exitCode, ex.GetType().Name, stopwatch.ElapsedMilliseconds);
        }
        finally
        {
            await host.StopAsync();
        }

        return exitCode;
    }

    /// <summary>True when <paramref name="ex"/> is an options-validation failure, or an aggregate of only those (several ValidateOnStart options).</summary>
    private static bool TryGetOptionsFailures(Exception ex, out IReadOnlyList<string> failures)
    {
        var all = new List<string>();
        var inner = ex is AggregateException aggregate ? aggregate.Flatten().InnerExceptions : [ex];
        foreach (var item in inner)
        {
            if (item is not OptionsValidationException validation)
            {
                failures = [];
                return false;
            }

            all.AddRange(validation.Failures);
        }

        failures = all;
        return all.Count > 0;
    }
}
