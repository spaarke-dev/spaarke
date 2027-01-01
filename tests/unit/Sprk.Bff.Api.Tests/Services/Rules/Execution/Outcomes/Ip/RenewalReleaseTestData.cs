using System.Text.Json;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405b part 2: a release holding one renewal cycle rule. The rule is the committed draft release's own maintenance fee
/// cycle under the key and version a test asks for, so its due Task type and the completion Actions the catalog declares for it are real content.
/// </summary>
internal static class RenewalReleaseTestData
{
    internal const string CycleRule = "US-PAT-MAINT-FEE-DISCOUNTED-NEXT";
    internal const string PaidAction = "US.PAT.MAINT.FEE.PAID";
    internal const string LapseAction = "US.PAT.MAINT.FEE.LAPSE_INSTRUCTED";

    internal const string NotPayableAction = "US.PAT.MAINT.FEE.NOT_PAYABLE";

    /// <summary>The committed catalogs where each Task type that records <see cref="PaidAction"/> has the notPayableAction <see cref="NotPayableAction"/> (task 405ad, rule 19).</summary>
    internal static CatalogSet CatalogWithNotPayable()
    {
        var documents = MissWorld.Release.Value.Catalog.Documents.Select(d => new KeyValuePair<string, CatalogDocument>(d.CatalogId, d with
        {
            ActionTypes = [.. d.ActionTypes, .. d.ActionTypes.Where(a => a.Code == PaidAction).Select(a => a with { Code = NotPayableAction })],
            TaskTypes = [.. d.TaskTypes.Select(t => t.RecordedActionCodes.Contains(PaidAction) ? t with { NotPayableActionCode = NotPayableAction } : t)],
        })).ToList();
        var result = CatalogSet.Create(documents);
        return result.Value ?? throw new InvalidOperationException("The test catalog did not load: " + string.Join("; ", result.Errors));
    }

    internal static ReleaseContentRead Holding(string ruleKey, int version, CatalogSet? catalog = null, string? dueTaskType = null)
    {
        var committed = MissWorld.Release.Value;
        var document = committed.Rules.First(r => r.Document.RuleKey == CycleRule).Document;
        document = document with { RuleKey = ruleKey, Version = version, Cycle = document.Cycle! with { DueTaskType = dueTaskType ?? document.Cycle!.DueTaskType } };
        return new ReleaseContentRead(ReleaseContentState.Found, new ReleaseBundleContent
        {
            ReleaseId = committed.ReleaseId,
            VersionLabel = committed.VersionLabel,
            Rules = [CompiledRule.Compile(document)],
            Calendars = committed.Calendars,
            Parameters = committed.Parameters,
            Catalog = catalog ?? committed.Catalog,
            SignalMaps = committed.SignalMaps,
        });
    }

    /// <summary>A job queue that keeps what it is given, or faults while <paramref name="fails"/> says so.</summary>
    internal static JobSubmissionService Jobs(List<JobContract> submitted, Func<bool>? fails = null)
    {
        var options = Options.Create(new ServiceBusOptions
        {
            QueueName = "test-jobs",
            CommunicationQueueName = "test-comms",
            ConnectionString = "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=k;SharedAccessKey=v",
        });
        var jobs = new Mock<JobSubmissionService>(MockBehavior.Strict, options, Mock.Of<ILogger<JobSubmissionService>>(), new Mock<ServiceBusClient>().Object);
        jobs.Setup(j => j.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>())).Returns<JobContract, CancellationToken>((job, ct) =>
        {
            if (ct.IsCancellationRequested)
                return Task.FromCanceled(ct);
            if (fails?.Invoke() == true)
                return Task.FromException(new TimeoutException("Simulated queue fault"));
            submitted.Add(job);
            return Task.CompletedTask;
        });
        return jobs.Object;
    }

    internal static EvaluateActionPayload PayloadOf(JobContract job) =>
        job.Payload!.Deserialize<EvaluateActionPayload>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
}
