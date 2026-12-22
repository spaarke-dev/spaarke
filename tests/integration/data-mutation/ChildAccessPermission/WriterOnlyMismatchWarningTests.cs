using FluentAssertions;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;
using WriteIdentity = Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.WriteIdentity;

namespace Sprk.Bff.Api.Tests.DataMutation.ChildAccessPermission;

/// <summary>
/// uac-r2 condition (i) on data-onboarding task 015 slice 4b (commit 4): when the shared column rule finds a writer-only column
/// and the writer-only refusal (<see cref="RecordTableRules.RefuseWriterOnlyColumns"/>) then answers null, the two disagree.
/// <see cref="InheritedAccessPermission.RefuseAppOnlyWrite"/> refuses the write as undecided (fail closed) AND logs a Warning with
/// the event code <see cref="InheritedAccessPermission.WriterOnlyMismatchEventCode"/>, naming the table and the column, never a
/// value. The two read the same registry, so the mismatch is seeded through the method's writer-only refusal parameter.
/// </summary>
public class WriterOnlyMismatchWarningTests
{
    [Theory]
    [InlineData(nameof(WriteIdentity.AppOnly))]
    [InlineData(nameof(WriteIdentity.Caller))]
    [InlineData(nameof(WriteIdentity.Playbook))]
    public void AWriterOnlyHitTheRefusalDoesNotConfirm_IsRefusedUndecided_AndLogsTheWarning(string identityName)
    {
        var identity = Enum.Parse<WriteIdentity>(identityName);
        var logger = new CapturingLogger();

        var refusal = InheritedAccessPermission.RefuseAppOnlyWrite(
            " SPRK_Event ", ["sprk_description", "sprk_RuleKey@odata.bind"], identity, logger,
            refuseWriterOnlyColumns: (_, _) => null);

        refusal.Should().NotBeNull("a writer-only hit is never accepted");
        refusal!.IsRefused.Should().BeTrue();
        refusal.RefusalCode.Should().Be(Spaarke.Dataverse.Invariants.AppOnlyColumnRule.Codes.Undecided);

        var warning = logger.Entries.Should().ContainSingle().Subject;
        warning.Level.Should().Be(LogLevel.Warning);
        warning.Message.Should().StartWith(InheritedAccessPermission.WriterOnlyMismatchEventCode + ":");
        warning.Message.Should().Contain("sprk_rulekey").And.Contain("sprk_event");
        InheritedAccessPermission.WriterOnlyMismatchEventCode.Should().Be("sdap.access.writer_only_mismatch");
    }

    [Fact]
    public void TheRefusalTheSeamAnswers_IsReturnedAsIs_AndNothingIsLogged()
    {
        var logger = new CapturingLogger();
        var seamed = RecordOwnerResolution.Refused("test.writer_only", "seamed");

        var refusal = InheritedAccessPermission.RefuseAppOnlyWrite(
            "sprk_event", ["sprk_runid"], WriteIdentity.AppOnly, logger, refuseWriterOnlyColumns: (_, _) => seamed);

        refusal.Should().BeSameAs(seamed);
        logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public void MustNotFire_TheRealRefusal_ConfirmsTheHit_SoTheWriterOnlyCodeIsReturned_AndNothingIsLogged()
    {
        var logger = new CapturingLogger();

        var refusal = InheritedAccessPermission.RefuseAppOnlyWrite("sprk_event", ["sprk_runid"], WriteIdentity.AppOnly, logger);

        refusal!.RefusalCode.Should().Be(RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode);
        logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public void MustNotFire_NoWriterOnlyHit_LogsNothing_AndTheSeamIsNotAsked()
    {
        var logger = new CapturingLogger();
        var asked = false;

        var refusal = InheritedAccessPermission.RefuseAppOnlyWrite(
            "sprk_event", ["sprk_description"], WriteIdentity.AppOnly, logger,
            refuseWriterOnlyColumns: (_, _) => { asked = true; return null; });

        refusal.Should().BeNull();
        asked.Should().BeFalse();
        logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public void WithNoLogger_TheMismatchIsStillRefusedUndecided()
    {
        var refusal = InheritedAccessPermission.RefuseAppOnlyWrite(
            "sprk_event", ["sprk_runid"], WriteIdentity.AppOnly, logger: null, refuseWriterOnlyColumns: (_, _) => null);

        refusal!.RefusalCode.Should().Be(Spaarke.Dataverse.Invariants.AppOnlyColumnRule.Codes.Undecided);
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
    }
}
