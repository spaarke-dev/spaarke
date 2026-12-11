using FluentAssertions;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using Sprk.Bff.Api.Services.Rules.Store;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice.OfficeNoticeTestSupport;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice;

/// <summary>spaarke-rules-engine-r1 task 505 (task 115: one resolver per release, never rebuilt per request).</summary>
public sealed class OfficeSignalMapSourceTests
{
    [Fact(DisplayName = "FR-31: nothing is held until a release is published")]
    public void NothingIsHeldAtFirst() => new OfficeSignalMapSource().Current.Should().BeNull();

    [Fact(DisplayName = "FR-31: the same release id and hash is the same resolver, a new release a new one")]
    public void OneResolverPerRelease()
    {
        var source = new OfficeSignalMapSource();

        var first = source.Publish(Loaded("r1", "h1"));
        var again = source.Publish(Loaded("r1", "h1"));
        var next = source.Publish(Loaded("r2", "h2"));

        first.Should().NotBeNull();
        again.Should().BeSameAs(first);
        next.Should().NotBeSameAs(first);
        source.Current.Should().BeSameAs(next);
    }

    [Fact(DisplayName = "FR-31: a pending release keeps what is held; no release or an unavailable store clears it (fail closed)")]
    public void PendingKeepsAndEverythingElseClears()
    {
        var source = new OfficeSignalMapSource();
        var held = source.Publish(Loaded());

        source.Publish(new RuleStoreLoad(RuleStoreLoadState.Pending)).Should().BeSameAs(held);
        source.Current.Should().BeSameAs(held);

        source.Publish(new RuleStoreLoad(RuleStoreLoadState.Unavailable, Reason: "x")).Should().BeNull();
        source.Current.Should().BeNull();

        source.Publish(Loaded());
        source.Publish(new RuleStoreLoad(RuleStoreLoadState.NoRelease)).Should().BeNull();
        source.Current.Should().BeNull();
    }
}
