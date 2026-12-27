using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// <see cref="LandingColumnProbe"/> (spaarke-data-onboarding-r1 task 016, owner decision 2026-12-14: reads that select task 012's
/// columns are tolerant of a missing schema): a present column is asked of metadata once for the process; an absent one is asked
/// again only after the recheck window (so applying task 012 is seen without a restart); a probe that faults answers "present"
/// (fail closed) and is not cached.
/// </summary>
public sealed class LandingColumnProbeTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero));
    private readonly List<(string Table, string Column)> _asked = [];
    private HashSet<string> _existing = new(StringComparer.OrdinalIgnoreCase) { "sprk_document.sprk_importbatch", "sprk_document.sprk_contentnotmigrated" };
    private Exception? _fault;

    private LandingColumnProbe Probe() => new(
        (table, column, _) =>
        {
            _asked.Add((table, column));
            return _fault is { } f ? Task.FromException<bool>(f) : Task.FromResult(_existing.Contains($"{table}.{column}"));
        },
        NullLogger.Instance, _time);

    [Fact]
    public async Task PresentColumn_IsAskedOfMetadataOnce_ForTheLifeOfTheProcess()
    {
        var probe = Probe();

        (await probe.ExistsAsync("sprk_document", "sprk_importbatch")).Should().BeTrue();
        _time.Advance(TimeSpan.FromDays(30));
        (await probe.ExistsAsync("sprk_document", "SPRK_ImportBatch")).Should().BeTrue("the key is case-insensitive");
        (await probe.ExistsAsync("sprk_document", "sprk_importbatch")).Should().BeTrue();

        _asked.Should().ContainSingle("a present column is cached for the process");
    }

    [Fact]
    public async Task AbsentColumn_IsAskedOnce_ThenAgainOnlyAfterTheRecheckWindow_AndIsSeenOnceTheSchemaIsApplied()
    {
        _existing.Clear();
        var probe = Probe();

        (await probe.ExistsAsync("sprk_event", "sprk_importbatch")).Should().BeFalse();
        (await probe.ExistsAsync("sprk_event", "sprk_importbatch")).Should().BeFalse();
        _asked.Should().ContainSingle("an absent column is cached inside the window");

        _existing.Add("sprk_event.sprk_importbatch"); // task 012 applied
        _time.Advance(LandingColumnProbe.AbsentRecheck - TimeSpan.FromSeconds(1));
        (await probe.ExistsAsync("sprk_event", "sprk_importbatch")).Should().BeFalse("still inside the window");

        _time.Advance(TimeSpan.FromSeconds(2));
        (await probe.ExistsAsync("sprk_event", "sprk_importbatch")).Should().BeTrue("the guard must not stay inert for the process's life");
        (await probe.ExistsAsync("sprk_event", "sprk_importbatch")).Should().BeTrue();
        _asked.Should().HaveCount(2);
    }

    [Fact]
    public async Task AFaultingProbe_AnswersPresent_AndIsNotCached()
    {
        _fault = new InvalidOperationException("metadata unavailable");
        var probe = Probe();

        (await probe.ExistsAsync("sprk_document", "sprk_importbatch")).Should().BeTrue("an unknown column set is not an absent one (fail closed)");
        (await probe.ExistsAsync("sprk_document", "sprk_importbatch")).Should().BeTrue();
        _asked.Should().HaveCount(2, "a fault is asked again next time");

        _fault = null;
        _existing.Clear();
        (await probe.ExistsAsync("sprk_document", "sprk_importbatch")).Should().BeFalse("a clean answer is believed");
    }

    [Fact]
    public async Task PresentAsync_ReturnsOnlyTheColumnsTheTableHas_InTheOrderGiven()
    {
        _existing = new(StringComparer.OrdinalIgnoreCase) { "sprk_document.sprk_contentnotmigrated" };
        var probe = Probe();

        var present = await probe.PresentAsync("sprk_document", ["sprk_importbatch", "sprk_contentnotmigrated"]);

        present.Should().Equal("sprk_contentnotmigrated");
    }
}
