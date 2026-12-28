using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 024 (NFR-01): ten parallel creates in one scope get ten distinct, consecutive reference numbers and none
/// fails. The store's alternate key is real, so a lost race is a refused write and a retry, as in Dataverse. Deterministic, as
/// <c>TrackingNumberAllocatorTests</c> is: every caller is held AFTER its first sequence read is answered until all ten have read,
/// so all ten pick the same number and contend for it (the worst case); no timing is involved.
/// </summary>
public class IpNumberingConcurrencyTests
{
    private const int Callers = 10;
    private const long Patent = 659490000;

    private static readonly Guid Family = Guid.Parse("a0240000-0000-4000-8000-0000000000f1");
    private static readonly Guid Office = Guid.Parse("a0240000-0000-4000-8000-0000000000f2");
    private static readonly Guid FilingType = Guid.Parse("a0240000-0000-4000-8000-0000000000f3");
    private static readonly DateTimeOffset In2027 = new(2027, 6, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly IpNumberStore _store = new();

    public IpNumberingConcurrencyTests()
    {
        _store.AddRecord(new Entity("sprk_ipfamily", Family) { [IpReferenceNumberAllocator.NumberColumn] = "ACME-P2027-0012" });
        _store.AddRecord(new Entity(IpReferenceNumberAllocator.OfficeTable, Office) { [IpReferenceNumberAllocator.OfficeCodeColumn] = "US" });
        _store.AddRecord(new Entity(IpIdentity.FilingTypeTable, FilingType) { [IpReferenceNumberAllocator.FilingTypeNumberSuffixColumn] = "C" });
    }

    /// <summary>Holds each of the first <see cref="Callers"/> sequence scans until all of them have been answered.</summary>
    private void HoldTheFirstReads()
    {
        var arrived = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _store.AfterSequenceRead = async () =>
        {
            var arrival = Interlocked.Increment(ref arrived);
            if (arrival > Callers)
                return;
            if (arrival == Callers)
                release.TrySetResult();
            await release.Task;
        };
    }

    private async Task<string[]> CreateTenAsync(IpRuleRow row, params (string Column, object? Value)[] attributes)
    {
        var assigned = new ConcurrentBag<string>();
        var refusals = await Task.WhenAll(Enumerable.Range(0, Callers).Select(_ => Task.Run(async () =>
        {
            var planned = await IpReferenceNumberAllocator.PlanAsync(row, _store.Reads, In2027, CancellationToken.None);
            planned.Refusal.Should().BeNull();
            return await IpReferenceNumberAllocator.WriteAsync(
                planned.Plan!, _store.Reads,
                async (number, norm, _) =>
                {
                    await _store.WriteAsync(row.Table, Guid.NewGuid(), number, norm, attributes);
                    assigned.Add(number);
                },
                IpNumberStore.IsDuplicateKey, NullLogger.Instance, CancellationToken.None);
        })));

        refusals.Should().OnlyContain(r => r == null, "k parallel creates need at most k attempts, and the bound is ten");
        return [.. assigned];
    }

    [Fact]
    public async Task TenParallelFamilyCreates_InOneScope_GetTenDistinctConsecutiveNumbers_AndNoneFails()
    {
        HoldTheFirstReads();
        var family = new IpRuleRow("sprk_ipfamily", new Dictionary<string, object?> { ["sprk_iptype"] = Patent });

        var numbers = await CreateTenAsync(family);

        numbers.Should().OnlyHaveUniqueItems("two parallel families must never share a number");
        numbers.OrderBy(n => n, StringComparer.Ordinal).Should().Equal(Enumerable.Range(1, Callers).Select(n => $"P2027-{n:D4}"),
            "consecutive: each winner wrote the highest + 1 it re-read");
        _store.WriteCalls.Should().BeGreaterThan(Callers, "all ten contended for the first number, so the nine losers retried");
        _store.Numbers("sprk_ipfamily").Should().HaveCount(Callers, "one row per create, none doubled");
    }

    [Fact]
    public async Task TenParallelRightCreates_InOneFamilyAndOffice_GetTenDistinctConsecutiveNumbers_AndNoneFails()
    {
        HoldTheFirstReads();
        var right = new IpRuleRow("sprk_ipright", new Dictionary<string, object?>
        {
            ["sprk_familyid"] = Family,
            ["sprk_officeid"] = Office,
            ["sprk_filingtypeid"] = FilingType,
        });

        var numbers = await CreateTenAsync(right,
            ("sprk_familyid", new EntityReference("sprk_ipfamily", Family)),
            ("sprk_officeid", new EntityReference(IpReferenceNumberAllocator.OfficeTable, Office)));

        numbers.Should().OnlyHaveUniqueItems();
        numbers.OrderBy(n => n, StringComparer.Ordinal).Should().Equal(Enumerable.Range(1, Callers).Select(n => $"ACME-P2027-0012-US{n:D2}C"));
        _store.WriteCalls.Should().BeGreaterThan(Callers);
    }
}
