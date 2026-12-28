using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Communication;

/// <summary>
/// spaarke-intake-pipeline-r1 task 041 (FR-18): the "Submit as request" suggestion, through the real
/// <see cref="CommunicationEnrichmentService.EnrichAsync(Guid, CommunicationDirection, NormalizedMessage, Guid?, CancellationToken)"/>.
/// One suggestion for a received email that asks for a legal review at ordinary mailboxes, none otherwise, and no other step depends on it.
/// </summary>
public sealed partial class EmailProposeSeamTests
{
    private const string LegalReview = "Request for legal review";
    private const string SubmitRequestField = "__submit_request__:email";
    private const string Ordinary = "team@contoso.example";
    private const string OtherOrdinary = "sales@contoso.example";
    private const string Intake = "intake@contoso.example";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnrichAsync_LegalReviewRequestAtAnOrdinaryMailbox_StoresOneFixedSuggestion(bool filed)
    {
        var mail = new ReviewMail { Filed = filed };

        await mail.EnrichAsync();

        var row = mail.Suggestions.Should().ContainSingle().Subject;
        row.Attributes.ToDictionary(a => a.Key, a => a.Value).Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_name"] = "Submit as request",
            ["sprk_communication"] = new EntityReference(CommunicationEntity, mail.Id),
            ["sprk_actortype"] = new OptionSetValue(ReviewActorTypeMachine),
            ["sprk_action"] = new OptionSetValue(ReviewActionProposed),
            ["sprk_actor"] = "email-submit-request",
            ["sprk_targetentity"] = "sprk_servicerequest",
            ["sprk_targetrecordid"] = string.Empty,
            ["sprk_targetfield"] = SubmitRequestField,
            ["sprk_aisuggestion"] = """{"kind":"submit-as-request","requireConfirm":true}""",
            ["ownerid"] = new EntityReference("team", RecordOwnershipResolverDouble.DefaultTeamId),
        }, "the row names the email and the suggestion only: no confidence, no source, no content");
        mail.Created.Should().OnlyContain(e => e.LogicalName == ReviewLogEntity, "a suggestion creates no request");
    }

    [Theory]
    [InlineData(Ordinary)]
    [InlineData("TEAM@Contoso.example")]
    [InlineData(Ordinary + "; " + OtherOrdinary)]
    public async Task EnrichAsync_EveryReceivingMailboxIsKnownAndNotIntake_Suggests(string deliveredTo)
    {
        // The second mailbox has no value in the flag, as every mailbox older than the column.
        var mail = new ReviewMail { DeliveredTo = deliveredTo };

        await mail.EnrichAsync();

        mail.Suggestions.Should().ContainSingle();
    }

    [Theory]
    [InlineData(Intake, "an intake mailbox makes its request itself")]
    [InlineData(Ordinary + "; " + Intake, "one of the mailboxes is an intake mailbox")]
    [InlineData("someone@elsewhere.example", "no mailbox account has the address")]
    [InlineData(Ordinary + "; someone@elsewhere.example", "one of the mailboxes is not known")]
    [InlineData("", "no mailbox is recorded")]
    [InlineData(null, "no mailbox is recorded (an email saved from Outlook)")]
    public async Task EnrichAsync_NotReceivedByOrdinaryMailboxesOnly_SuggestsNothing(string? deliveredTo, string because)
    {
        var mail = new ReviewMail { DeliveredTo = deliveredTo };

        await mail.EnrichAsync();

        mail.Suggestions.Should().BeEmpty(because);
    }

    [Theory]
    [InlineData("the flag column does not exist")]
    [InlineData("the email cannot be read")]
    [InlineData("the earlier suggestions cannot be read")]
    [InlineData("the suggestion cannot be stored")]
    [InlineData("the switch cannot be read")]
    public async Task EnrichAsync_WhenTheSuggestionStepFaults_SuggestsNothingAndTheOtherStepsStillRun(string fault)
    {
        var mail = new ReviewMail { Fault = fault };

        await mail.EnrichAsync();

        mail.Suggestions.Should().BeEmpty();
        mail.FaultsRaised.Should().Be(1, "the step reached the fault");
        mail.TriageWasStored.Should().BeTrue("triage runs before the step");
        mail.Assessments.Should().Be(1, "the assessment runs after the step");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(LegalReview, "Dismiss")]
    [InlineData("Client instruction", "Route")]
    [InlineData("request for legal review", "Route")]
    public async Task EnrichAsync_TriageDoesNotSignalARequest_SuggestsNothingAndReadsNoMailbox(string? category, string? outcome)
    {
        var mail = new ReviewMail
        {
            Triage = category is null ? null : new CommunicationTriageResult(category, "s", [], "Medium", outcome),
        };

        await mail.EnrichAsync();

        mail.Suggestions.Should().BeEmpty();
        mail.MailboxReads.Should().Be(0);
    }

    [Fact]
    public async Task EnrichAsync_TriageWithoutAnOutcome_StillSuggests()
    {
        var mail = new ReviewMail { Triage = new CommunicationTriageResult(LegalReview, "s", [], null, null) };

        await mail.EnrichAsync();

        mail.Suggestions.Should().ContainSingle();
    }

    [Fact]
    public async Task EnrichAsync_AnEmailWeSent_SuggestsNothingAndReadsNoMailbox()
    {
        var mail = new ReviewMail();

        await mail.EnrichAsync(CommunicationDirection.Outgoing);

        mail.Suggestions.Should().BeEmpty();
        mail.MailboxReads.Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task EnrichAsync_SwitchOffOrNotSet_SuggestsNothingAndReadsNoMailbox(bool? setting)
    {
        var mail = new ReviewMail
        {
            Options = setting is { } value ? TestIntakeOptions.WithDoor("JobBSuggest", value) : TestIntakeOptions.WithDoor("Email", true),
        };

        await mail.EnrichAsync();

        mail.Suggestions.Should().BeEmpty();
        mail.MailboxReads.Should().Be(0);
    }

    [Theory]
    [InlineData(100000001)] // Proposed: still open
    [InlineData(100000002)] // Approved
    [InlineData(100000003)] // Overriden
    [InlineData(100000004)] // Dismissed
    [InlineData(100000005)] // Applied
    public async Task EnrichAsync_AnEarlierRowOfTheSuggestion_StandsWhateverItsAction(int action)
    {
        var mail = new ReviewMail();
        mail.Log.Add(new Entity(ReviewLogEntity, Guid.NewGuid())
        {
            ["sprk_communication"] = new EntityReference(CommunicationEntity, mail.Id),
            ["sprk_targetentity"] = "sprk_servicerequest",
            ["sprk_targetfield"] = SubmitRequestField,
            ["sprk_action"] = new OptionSetValue(action),
        });

        await mail.EnrichAsync();

        mail.Created.Should().BeEmpty();
    }

    [Fact]
    public async Task EnrichAsync_ASecondEnrichment_AddsNothing_AlsoWhenItDoesNotSeeTheFirstRow()
    {
        var mail = new ReviewMail();
        await mail.EnrichAsync();

        await mail.EnrichAsync();
        mail.LogIsStale = true; // the two enrichments overlap: each read the log before the other wrote
        await mail.EnrichAsync();

        mail.Suggestions.Should().ContainSingle();
        mail.Lines.Should().NotContain(l => l.Level >= LogLevel.Warning, "a suggestion that is already there is not a fault");
    }

    [Fact]
    public async Task EnrichAsync_OtherProposalsAndOtherEmails_DoNotSuppressTheSuggestion()
    {
        var mail = new ReviewMail();
        Entity Row(Guid email, string field) => new(ReviewLogEntity, Guid.NewGuid())
        {
            ["sprk_communication"] = new EntityReference(CommunicationEntity, email),
            ["sprk_targetentity"] = "sprk_servicerequest",
            ["sprk_targetfield"] = field,
            ["sprk_action"] = new OptionSetValue(ReviewActionProposed),
        };
        mail.Log.Add(Row(mail.Id, "sprk_duedate"));
        mail.Log.Add(Row(Guid.NewGuid(), SubmitRequestField));

        await mail.EnrichAsync();

        mail.Created.Should().ContainSingle();
    }

    [Fact]
    public async Task EnrichAsync_WhenItSuggests_NothingOfTheEmailOrItsTriageIsInTheLogs()
    {
        var mail = new ReviewMail();

        await mail.EnrichAsync();

        mail.Suggestions.Should().ContainSingle();
        var lines = string.Join("\n", mail.Lines.Select(l => l.Text));
        lines.Should().Contain("email-submit-request").And.Contain(mail.Id.ToString());
        foreach (var content in new[] { "Kestrel", "indemnity", "Harrier", "Friday", "counterparty@firm.example", Ordinary })
        {
            lines.Should().NotContain(content);
        }
    }

    /// <summary>One received email that asks for a legal review, over an in-memory Dataverse boundary that applies each query's conditions.</summary>
    private sealed class ReviewMail
    {
        private const string Provenance =
            """
            {"version":1,"direction":"Incoming","decision":{"status":"PendingReview","autoFiled":false,"killSwitchEnabled":true,"autoFileThreshold":0.85,"topDeterministicConfidence":0.0,"topConfidence":0.6,"aiInvolved":true,"reason":"test"},"rungsFired":["AiClassification"],"candidates":[],"signals":[{"category":"client-instruction","confidence":0.6,"provenance":"ai-classify:category=client-instruction:urgency=normal:types=[sprk_matter]:actions=[review]:Review.","obligations":[]}]}
            """;

        private static readonly Entity[] Accounts =
        [
            Account(Ordinary, false), Account(OtherOrdinary, null), Account(Intake, true),
        ];

        public Guid Id { get; } = Guid.NewGuid();
        public string? DeliveredTo { get; init; } = Ordinary;
        public bool Filed { get; init; }
        public string? Fault { get; init; }
        public CommunicationTriageResult? Triage { get; init; } =
            new(LegalReview, "Harrier wants the indemnity reviewed.", ["Answer by Friday"], "High", "Route");
        public IOptionsMonitor<IntakePipelineOptions> Options { get; init; } = TestIntakeOptions.WithDoor("JobBSuggest", true);
        public bool LogIsStale { get; set; }

        public List<Entity> Log { get; } = [];
        public List<Entity> Created { get; } = [];
        public List<(LogLevel Level, string Text)> Lines { get; } = [];
        public int MailboxReads { get; private set; }
        public int FaultsRaised { get; private set; }
        public int Assessments { get; private set; }
        public bool TriageWasStored { get; private set; }

        public IReadOnlyList<Entity> Suggestions =>
            Log.Where(r => r.GetAttributeValue<string>("sprk_targetfield") == SubmitRequestField).ToList();

        public Task EnrichAsync(CommunicationDirection direction = CommunicationDirection.Incoming)
        {
            var entities = new Mock<IGenericEntityService>(MockBehavior.Loose);
            entities.Setup(s => s.RetrieveAsync(CommunicationEntity, Id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, Guid _, string[] columns, CancellationToken _) => ReadEmail(columns));
            entities.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression query, CancellationToken _) => Read(query));
            entities.Setup(s => s.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Entity row, CancellationToken _) => Create(row));
            entities.Setup(s => s.UpdateAsync(CommunicationEntity, Id, It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Callback(() => TriageWasStored = true)
                .Returns(Task.CompletedTask);

            var triage = new Mock<ICommunicationTriageAi>();
            triage.Setup(t => t.TriageAsync(It.IsAny<CommunicationTriageRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(Triage);
            var assessed = new Mock<ICommunicationAssessedProducer>();
            assessed.Setup(p => p.PublishAsync(It.IsAny<CommunicationAssessedSignal>(), It.IsAny<CancellationToken>()))
                .Callback(() => Assessments++)
                .Returns(Task.CompletedTask);
            var options = new Mock<IOptionsMonitor<IntakePipelineOptions>>();
            options.Setup(o => o.CurrentValue).Returns(() =>
            {
                RaiseIf("the switch cannot be read");
                return Options.CurrentValue;
            });

            var sut = new CommunicationEnrichmentService(
                EnrichmentScopeFactoryStub.Create(
                    Mock.Of<IPostUploadIndexingEnqueuer>(), triage.Object, new NullCommunicationProposeAi(), new NullCommunicationCreateTaskAi()),
                entities.Object,
                new ConfigurationBuilder().Build(),
                assessed.Object,
                Mock.Of<IActionSeam>(),
                TestRoutingGate.Disabled(),
                new RecordOwnershipResolverDouble(),
                Mock.Of<IFieldMappingDataverseService>(),
                options.Object,
                new LineLogger(Lines));

            return sut.EnrichAsync(
                Id, direction,
                new NormalizedMessage
                {
                    Direction = direction,
                    From = "counterparty@firm.example",
                    To = [Ordinary],
                    Subject = "Kestrel supply agreement",
                    BodyText = "Can you look at the indemnity in the Kestrel supply agreement by Friday?",
                },
                archivedDocumentId: null, CancellationToken.None);
        }

        private static Entity Account(string address, bool? isIntake)
        {
            var row = new Entity("sprk_communicationaccount", Guid.NewGuid()) { ["sprk_emailaddress"] = address };
            if (isIntake is { } flag)
            {
                row["sprk_isintakemailbox"] = flag;
            }

            return row;
        }

        private Entity ReadEmail(string[] columns)
        {
            var stored = new Entity(CommunicationEntity, Id) { ["sprk_associationprovenance"] = Provenance };
            if (Filed)
            {
                stored["sprk_regardingmatter"] = new EntityReference(MatterEntity, MatterId);
            }

            if (DeliveredTo is not null)
            {
                stored["sprk_deliveredmailboxes"] = DeliveredTo;
            }

            if (columns.Contains("sprk_deliveredmailboxes"))
            {
                MailboxReads++;
                RaiseIf("the email cannot be read");
            }

            var row = new Entity(CommunicationEntity, Id);
            foreach (var (column, value) in stored.Attributes.Where(a => columns.Contains(a.Key)))
            {
                row[column] = value;
            }

            return row;
        }

        private EntityCollection Read(QueryExpression query)
        {
            if (query.EntityName == "sprk_communicationaccount")
            {
                MailboxReads++;
                if (query.ColumnSet.Columns.Contains("sprk_isintakemailbox"))
                {
                    RaiseIf("the flag column does not exist");
                }

                return new EntityCollection(Accounts.Where(a => Meets(a, query)).ToList());
            }

            if (query.EntityName != ReviewLogEntity)
            {
                return new EntityCollection();
            }

            if (query.Criteria.Conditions.Any(c => c.Values.Contains(SubmitRequestField)))
            {
                RaiseIf("the earlier suggestions cannot be read");
            }

            return LogIsStale ? new EntityCollection() : new EntityCollection(Log.Where(r => Meets(r, query)).ToList());
        }

        private static bool Meets(Entity row, QueryExpression query) => query.Criteria.Conditions.All(condition =>
        {
            condition.Operator.Should().BeOneOf(ConditionOperator.Equal, ConditionOperator.In);
            var value = row.GetAttributeValue<object>(condition.AttributeName);
            var text = value is EntityReference reference ? reference.Id.ToString() : value?.ToString();
            return condition.Values.Any(v => string.Equals(v.ToString(), text, StringComparison.OrdinalIgnoreCase));
        });

        private Guid Create(Entity row)
        {
            RaiseIf("the suggestion cannot be stored");
            if (Log.Any(r => r.Id == row.Id))
            {
                // As DataverseServiceClientImpl.CreateAsync reports a create whose id is taken.
                var fault = new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040237), Message = "Cannot insert duplicate key." };
                throw new InvalidOperationException("create failed", new FaultException<OrganizationServiceFault>(fault, fault.Message));
            }

            Created.Add(row);
            Log.Add(row);
            return row.Id;
        }

        private void RaiseIf(string fault)
        {
            if (Fault == fault)
            {
                FaultsRaised++;
                throw new InvalidOperationException(fault);
            }
        }
    }

    private sealed class LineLogger(List<(LogLevel Level, string Text)> lines) : ILogger<CommunicationEnrichmentService>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Add((logLevel, $"{formatter(state, exception)} {exception}"));
    }
}
