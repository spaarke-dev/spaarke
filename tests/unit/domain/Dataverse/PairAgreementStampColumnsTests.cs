using FluentAssertions;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// spaarke-ip-module-r1 task 030 fix (uac-r2 review of F2, 2026-12-09): <c>OwnedChildWrite.PairAgreementColumns</c> used to add
/// EVERY <see cref="CoreAncestorResolver.CoreAncestorLookups"/> column for a stamped child. The fix adds only the stamp columns
/// <see cref="RecordFamilyEdges"/> declares on the table, so that a table lacking the IP family stamp (Decision Record, Signal)
/// is never asked for it. This pins that the narrowing dropped nothing else: every stamped child still gets every core
/// lookup it had before, apart from the IP family stamp, which only the tables that carry it get. A dropped column would let a
/// re-file skip its pair-agreement check.
/// </summary>
public sealed class PairAgreementStampColumnsTests
{
    private const string IpFamilyStamp = "sprk_regardingipfamily";

    [Fact]
    public void PairAgreementColumns_ForEveryStampedChild_KeepsEveryCoreLookupExceptTheIpFamilyStamp()
    {
        var preIpLookups = CoreAncestorResolver.CoreAncestorLookups
            .Select(l => l.LookupAttribute)
            .Where(c => !string.Equals(c, IpFamilyStamp, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        // The IP tables (sprk_ip*) are new in this project and carry only the family stamp, so they had no "before".
        var preIpTables = CoreAncestorResolver.StampSourceColumns.Keys
            .Where(t => !t.StartsWith("sprk_ip", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        preIpTables.Should().NotBeEmpty();

        var dropped = preIpTables
            .SelectMany(t => preIpLookups
                .Where(c => !OwnedChildWrite.PairAgreementColumns(t).ContainsKey(c))
                .Select(c => $"{t}.{c}"))
            .ToArray();

        dropped.Should().BeEmpty("the F2 narrowing must keep every pre-IP core lookup on every existing stamped child");
    }

    [Fact]
    public void PairAgreementColumns_ForAnIpRightLink_HasTheIpFamilyStampOnly()
    {
        OwnedChildWrite.PairAgreementColumns("sprk_iprightlink").Keys
            .Should().Contain(IpFamilyStamp)
            .And.NotContain(CoreAncestorResolver.CoreAncestorLookups
                .Select(l => l.LookupAttribute)
                .Where(c => !string.Equals(c, IpFamilyStamp, StringComparison.OrdinalIgnoreCase)));
    }

    // uac-r2 pin change (task 023 criterion 4, 2026-12-09). OLD rule: a Decision Record omits the IP family stamp (it had no column).
    // NEW rule: a Decision Record carries it (sprk_regardingipfamily, live 2026-12-09; filed under an IP right for a non-routine close),
    // so a re-file's pair-agreement check covers it; the Signal still does not (no R1 producer files a Signal under a right).
    [Fact]
    public void PairAgreementColumns_ForADecisionRecord_HasTheIpFamilyStamp_AndForASignal_DoesNot()
    {
        OwnedChildWrite.PairAgreementColumns("sprk_decisionrecord").Keys
            .Should().Contain(k => string.Equals(k, IpFamilyStamp, StringComparison.OrdinalIgnoreCase));
        OwnedChildWrite.PairAgreementColumns("sprk_signal").Keys
            .Should().NotContain(k => string.Equals(k, IpFamilyStamp, StringComparison.OrdinalIgnoreCase));
    }
}
