using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Xunit;

namespace Spaarke.Rules.Tests.Plans;

/// <summary>
/// Every outcome of design section 8.1 maps to an intent kind (FR-18, ADR-039), or is explicitly reserved. The table below is the
/// design's table; a test reads design.md and fails when a row appears there that is not decided here.
/// </summary>
public class OutcomeIntentMapTests
{
    // One row per row of the design 8.1 table, by the name the design uses. Kind null means reserved in R1: the outcome type loads
    // so a document that uses it is reported, and it is never planned (UpdateRecordFamily R2, CalendarEntry Phase 4, CreateTodo to-do domain).
    // Examples are uninitialised instances: the map reads the type, never a field.
    private static readonly (string DesignOutcome, IntentKind? Kind, Type[] OutcomeTypes)[] Design81 =
    [
        ("CreateEvent (Task)", IntentKind.CreateTask, []),
        ("CreateEvent (system Action)", IntentKind.CreateTask, [typeof(CreateEventOutcome)]),
        ("CloseEvent / SupersedeEvent", IntentKind.CloseTask, [typeof(CloseEventOutcome), typeof(SupersedeEventOutcome)]),
        ("UpdateField", IntentKind.UpdateField, [typeof(UpdateFieldOutcome)]),
        ("CreateRecord", IntentKind.CreateRecord, [typeof(CreateRecordOutcome)]),
        ("CreateFamilyMembers", IntentKind.CreateFamilyMembers, [typeof(CreateFamilyMembersOutcome)]),
        ("UpdateRecordFamily", null, [typeof(ReservedUpdateRecordFamilyOutcome)]),
        ("Notify", IntentKind.Notify, [typeof(NotifyOutcome)]),
        ("Email", IntentKind.EmailDraft, [typeof(EmailOutcome)]),
        ("CreateTodo", null, [typeof(ReservedCreateTodoOutcome)]),
        ("CalendarEntry", null, [typeof(ReservedCalendarEntryOutcome)]),
    ];

    public static IEnumerable<object[]> Rows() => Design81.Select(r => new object[] { r.DesignOutcome });

    [Theory(DisplayName = "FR-18: every design 8.1 outcome maps to an intent kind, or is reserved")]
    [MemberData(nameof(Rows))]
    public void EveryDesignOutcomeMapsToAKind(string designOutcome)
    {
        var row = Design81.Single(r => r.DesignOutcome == designOutcome);

        if (row.OutcomeTypes.Length == 0)
        {
            // A Task is a block member, not an outcome object.
            Assert.Equal(row.Kind, OutcomeIntentMap.TaskMemberKind);
            return;
        }

        foreach (var type in row.OutcomeTypes)
        {
            Assert.Equal(row.Kind, OutcomeIntentMap.KindOf(Uninitialized(type)));
        }
    }

    [Fact(DisplayName = "FR-18: the table is the design's table: no row of design 8.1 is undecided here, and none is invented")]
    public void TheTableMatchesTheDesign()
    {
        Assert.Equal(
            DesignRows().Order(StringComparer.Ordinal),
            Design81.Select(r => r.DesignOutcome).Order(StringComparer.Ordinal));
    }

    [Fact(DisplayName = "ADR-039: every outcome type the rule model registers is decided: a kind, or reserved")]
    public void EveryRegisteredOutcomeTypeIsDecided()
    {
        var types = typeof(RuleOutcome).GetCustomAttributes<JsonDerivedTypeAttribute>().Select(a => a.DerivedType).ToList();

        Assert.NotEmpty(types);
        foreach (var type in types)
        {
            var kind = OutcomeIntentMap.KindOf(Uninitialized(type));
            if (typeof(RuleReservedOutcome).IsAssignableFrom(type))
            {
                Assert.Null(kind);
            }
            else
            {
                Assert.NotNull(kind);
            }
        }

        // The table above names every registered type once.
        Assert.Equal(
            types.Select(t => t.Name).Order(StringComparer.Ordinal),
            Design81.SelectMany(r => r.OutcomeTypes).Select(t => t.Name).Order(StringComparer.Ordinal));
    }

    [Fact(DisplayName = "ADR-039: every intent kind is reachable: from a member, from an outcome, or from a named rule type or recalculation")]
    public void EveryKindHasASource()
    {
        var reached = Design81.Where(r => r.Kind is not null).Select(r => r.Kind!.Value).ToHashSet();

        // No outcome produces these two: a CycleSchedule rule raises a renewal (task 109), a recalculation over an edited Task holds a change (FR-17).
        var withoutOutcome = new[] { IntentKind.RaiseRenewal, IntentKind.HoldChange };

        Assert.Equal(
            Enum.GetValues<IntentKind>().Except(withoutOutcome).Order(),
            reached.Order());
    }

    [Fact(DisplayName = "Negative: an outcome type nobody decided is refused, not guessed")]
    public void AnUnknownOutcomeTypeIsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => OutcomeIntentMap.KindOf(new UndecidedOutcome()));
    }

    [Fact(DisplayName = "Negative: a null outcome is refused")]
    public void ANullOutcomeIsRefused()
    {
        Assert.Throws<ArgumentNullException>(() => OutcomeIntentMap.KindOf(null!));
    }

    private sealed record UndecidedOutcome : RuleOutcome;

    private static RuleOutcome Uninitialized(Type type) => (RuleOutcome)RuntimeHelpers.GetUninitializedObject(type);

    /// <summary>The first column of the design 8.1 table, backticks removed.</summary>
    private static IReadOnlyList<string> DesignRows()
    {
        var lines = File.ReadAllLines(FindDesign());
        var start = Array.FindIndex(lines, l => l.StartsWith("### 8.1 ", StringComparison.Ordinal));
        var end = Array.FindIndex(lines, start + 1, l => l.StartsWith("### 8.2 ", StringComparison.Ordinal));
        Assert.True(start >= 0 && end > start, "design.md has no 8.1 section.");

        return lines[(start + 1)..end]
            .Where(l => l.StartsWith("| `", StringComparison.Ordinal))
            .Select(l => l.Split('|')[1].Replace("`", string.Empty, StringComparison.Ordinal).Trim())
            .ToList();
    }

    private static string FindDesign()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "projects", "spaarke-rules-engine-r1", "design.md");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("projects/spaarke-rules-engine-r1/design.md was not found above " + AppContext.BaseDirectory);
    }
}
