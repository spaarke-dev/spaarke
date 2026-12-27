// =====================================================================================
//  Docketing perf harness. The run tag, the volume-model profiles (notes/volume-model.md sections 3, 4.1, 4.2), the load plan,
//  the deterministic synthetic row builders, and the M3 matrix plan.
//
//  Row-shape rules (uac-r2 reviewer and BFF job map, 2026-12-22), enforced by builders and checked in selftest:
//    1. sprk_source is never set, and no engine-stamp column is set (rule key, release, run id, engine right, ...).
//    2. Self-contained: no row references a real record. sprk_event rows carry NO lookup at all (the link from an Action or Task to its
//       right is kept in the row name). sprk_ipright points only at a tagged sprk_ipfamily row (the column is required).
//       No owner, team, sharing or secure value is set: the signed-in user owns every row.
//    3. Every row of every table carries overriddencreatedon = 2026-12-01T00:00:00Z (RecordRepairPassJob scans createdon after its
//       go-live; the override keeps synthetic rows out of its scan).
//    4. No sprk_regarding* lookup on sprk_event (CoreAncestorStampReconciliationJob reacts to filed-under links).
// =====================================================================================

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Docketing.PerfHarness;

internal static class Tag
{
    private static readonly Regex Valid = new("^[a-z0-9]{2,16}$", RegexOptions.Compiled);

    /// <summary>A run tag: lower-case letters and digits, 2 to 16. Dataverse compares text without case, so 'V1' would match (and delete) the rows of 'v1'. It never contains '-' or '_' or a wildcard, so "PERF-DK-{run}-" prefixes never overlap.</summary>
    public static string Validate(string run) =>
        Valid.IsMatch(run) ? run : throw new ArgumentException($"Run tag '{run}' is not valid: use 2 to 16 lower-case letters or digits.");

    public static string Prefix(string run) => $"PERF-DK-{Validate(run)}-";

    public static string SourceSystem(string run) => $"PERFDK-{Validate(run)}";

    public static bool IsTagged(string? name, string run) => name is not null && name.StartsWith(Prefix(run), StringComparison.Ordinal);
}

internal static class Names
{
    public const string Event = "sprk_event";
    public const string EventId = "sprk_eventid";
    public const string EventName = "sprk_eventname";
    public const string Right = "sprk_ipright";
    public const string RightId = "sprk_iprightid";
    public const string Family = "sprk_ipfamily";
    public const string FamilyId = "sprk_ipfamilyid";
    public const string RightName = "sprk_name";
    public const string SourceSystem = "sprk_sourcesystem";
    public const string SourceId = "sprk_sourceid";
    public const string OverriddenCreatedOn = "overriddencreatedon";

    /// <summary>Every column that must never be set on a synthetic sprk_event: the origin and the engine stamps (EngineEventColumns.WriterOnly plus sprk_source, sprk_finalduedate).</summary>
    public static readonly string[] ForbiddenEventColumns =
    {
        "sprk_source", "sprk_rulekey", "sprk_ruleversion", "sprk_releaseid", "sprk_contenthash", "sprk_engineversion", "sprk_calendarversion",
        "sprk_sourceaction", "sprk_runid", "sprk_fieldprovenance", "sprk_officetimezone", "sprk_engineright", "sprk_blockid", "sprk_memberkey",
        "sprk_closuregroup", "sprk_familystatus", "sprk_intentkey", "sprk_candidateid", "sprk_sourcedocument", "sprk_confirmationstate",
        "sprk_completionoutcome", "sprk_intakechannel", "sprk_confidenceband", "sprk_candidatepayload", "sprk_candidatefinished", "sprk_finalduedate",
        "ownerid", "owningteam", "owninguser",
    };

    /// <summary>The 2026-12-01 override applied to every synthetic row.</summary>
    public static readonly DateTime OverriddenCreatedOnValue = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
}

[Flags]
internal enum Groups
{
    None = 0,
    Rights = 1,        // families and rights
    Actions = 2,
    ClosedTasks = 4,
    OpenTasks = 8,
    OldDocket = 16,
    Default = Rights | Actions | ClosedTasks | OpenTasks,
    All = Default | OldDocket,
}

internal sealed record StateCounts(int Active, int InForce, int Closed);

internal sealed record Profile(string Name, StateCounts Trademark, StateCounts Patent, StateCounts Design)
{
    public int Assets => Total(Trademark) + Total(Patent) + Total(Design);
    public int Active => Trademark.Active + Patent.Active + Design.Active;
    public int InForce => Trademark.InForce + Patent.InForce + Design.InForce;
    private static int Total(StateCounts c) => c.Active + c.InForce + c.Closed;

    /// <summary>Volume model section 4.1, exact per-type and per-state counts (the same as the task 015 generator profiles).</summary>
    public static Profile Get(string name) => name.ToLowerInvariant() switch
    {
        "small" => new Profile("small", new(1087, 5435, 3261), new(1087, 2174, 1087), new(272, 272, 326)),
        "mid" => new Profile("mid", new(10000, 50000, 30000), new(10000, 20000, 10000), new(2500, 2500, 3000)),
        _ => throw new ArgumentException($"Unknown profile '{name}': small or mid."),
    };
}

internal sealed record Scenario(string Name, int OpenPerActive, double OpenPerInForce, double OldDocketPerOpen, int ActionsPerAsset, int ClosedTasksPerAsset)
{
    /// <summary>Volume model section 3 and 4.2: base and stress multipliers (Actions 10 and 21, closed Tasks 20 and 49 per asset).</summary>
    public static Scenario Get(string name) => name.ToLowerInvariant() switch
    {
        "base" => new Scenario("base", 5, 1.5, 1.0, 10, 20),
        "stress" => new Scenario("stress", 10, 3.0, 1.5, 21, 49),
        _ => throw new ArgumentException($"Unknown scenario '{name}': base or stress."),
    };
}

/// <summary>What a load writes, per table. Counts only: this is what --plan-only prints.</summary>
internal sealed record LoadPlan(string Run, Profile Profile, Scenario Scenario, int? Limit, Groups Groups, DateTime AsOf)
{
    public const int RightsPerFamily = 2;

    private int Cap(int n) => Limit is { } l ? Math.Min(n, l) : n;

    public int RightCount => Groups.HasFlag(Groups.Rights) ? Cap(Profile.Assets) : 0;
    public int FamilyCount => (RightCount + RightsPerFamily - 1) / RightsPerFamily;
    public int ActionCount => Groups.HasFlag(Groups.Actions) ? Cap(Profile.Assets * Scenario.ActionsPerAsset) : 0;
    public int ClosedTaskCount => Groups.HasFlag(Groups.ClosedTasks) ? Cap(Profile.Assets * Scenario.ClosedTasksPerAsset) : 0;
    public int OpenTaskCountFull => (int)Math.Round(Profile.Active * Scenario.OpenPerActive + Profile.InForce * Scenario.OpenPerInForce);
    public int OpenTaskCount => Groups.HasFlag(Groups.OpenTasks) ? Cap(OpenTaskCountFull) : 0;
    public int OldDocketCount => Groups.HasFlag(Groups.OldDocket) ? Cap((int)Math.Round(OpenTaskCountFull * Scenario.OldDocketPerOpen)) : 0;
    public int EventCount => ActionCount + ClosedTaskCount + OpenTaskCount + OldDocketCount;
    public int TotalRows => FamilyCount + RightCount + EventCount;

    /// <summary>Right count of the whole profile, whether or not its group is selected (read plans and name arithmetic use it).</summary>
    public int RightsForNames => Cap(Profile.Assets);

    public IEnumerable<(string Table, string What, int Rows)> Lines()
    {
        yield return (Names.Family, "families (2 rights each)", FamilyCount);
        yield return (Names.Right, "rights (assets)", RightCount);
        yield return (Names.Event, "Actions (kind A)", ActionCount);
        yield return (Names.Event, "closed Tasks (kind C)", ClosedTaskCount);
        yield return (Names.Event, "open Tasks (kind T)", OpenTaskCount);
        yield return (Names.Event, "old-docket rows (kind D)", OldDocketCount);
    }

    public void Print(TextWriter w)
    {
        w.WriteLine($"load-assets plan: run={Run} profile={Profile.Name} scenario={Scenario.Name} limit={(Limit?.ToString(CultureInfo.InvariantCulture) ?? "none")} groups={Groups} as-of={AsOf:yyyy-MM-dd}");
        foreach (var (table, what, rows) in Lines()) w.WriteLine($"  {table,-14} {what,-26} {rows,10:N0}");
        w.WriteLine($"  {"sprk_event",-14} {"events total",-26} {EventCount,10:N0}");
        w.WriteLine($"  {"TOTAL ROWS",-14} {"",-26} {TotalRows,10:N0}");
        w.WriteLine($"  tag: names start '{Tag.Prefix(Run)}'; rights and families also carry sprk_sourcesystem '{Tag.SourceSystem(Run)}'.");
    }

    // ---- name arithmetic: keys are indexes, names and ids are derived from them ----
    public static string FamilySourceId(int f) => $"F{f:D7}";
    public static string RightSourceId(int r) => $"R{r:D7}";
    public string FamilyName(int f) => $"{Tag.Prefix(Run)}F-{f:D7}";
    public string RightName(int r) => $"{Tag.Prefix(Run)}R-{r:D7}";
    public Guid FamilyIdOf(int f) => GuidV5.For(Run, $"F:{f}");
    public Guid RightIdOf(int r) => GuidV5.For(Run, $"R:{r}");
    public Guid EventIdOf(char kind, int i) => GuidV5.For(Run, $"E:{kind}:{i}");

    /// <summary>
    /// Event names. The link to the asset is kept in the name, never in a lookup: an Action is "...-A-{j}-R{right}", a Task or old-docket row
    /// is "...-T-{i}-A{action}". The M2 range reads and cleanup both work on the "PERF-DK-{run}-" prefix.
    /// </summary>
    public string EventName(char kind, int i)
    {
        var p = Tag.Prefix(Run);
        return kind switch
        {
            'A' => RightsForNames > 0 ? $"{p}A-{i:D8}-{RightSourceId(i % RightsForNames)}" : $"{p}A-{i:D8}",
            _ => ActionCount > 0 ? $"{p}{kind}-{i:D8}-A{i % ActionCount:D8}" : $"{p}{kind}-{i:D8}",
        };
    }

    /// <summary>The (low, high) event-name bounds of one index range of a kind, for a range read: name >= low and name &lt; high.</summary>
    public string EventRangeBound(char kind, int index) => $"{Tag.Prefix(Run)}{kind}-{index:D8}";

    public string RightRangeBound(int index) => RightSourceId(index);

    private static readonly (string Type, int TypeCode)[] TypeOrder = { ("TM", 659490003), ("PAT", 659490000), ("DES", 659490002) };

    /// <summary>The IP type code and state of right index r, in the profile's own order (trademarks, patents, designs; each active, in force, closed).</summary>
    public (string Type, int IpTypeCode, string State) RightKind(int r)
    {
        var segments = new[]
        {
            (0, Profile.Trademark.Active, "ACTIVE"), (0, Profile.Trademark.InForce, "INFORCE"), (0, Profile.Trademark.Closed, "CLOSED"),
            (1, Profile.Patent.Active, "ACTIVE"), (1, Profile.Patent.InForce, "INFORCE"), (1, Profile.Patent.Closed, "CLOSED"),
            (2, Profile.Design.Active, "ACTIVE"), (2, Profile.Design.InForce, "INFORCE"), (2, Profile.Design.Closed, "CLOSED"),
        };
        var rest = r;
        foreach (var (t, count, state) in segments)
        {
            if (rest < count) return (TypeOrder[t].Type, TypeOrder[t].TypeCode, state);
            rest -= count;
        }
        var last = TypeOrder[^1];
        return (last.Type, last.TypeCode, "CLOSED");
    }
}

internal static class Rows
{
    public const string TaskTypeCode = "PERFDK.TASK";
    public const string ActionTypeCode = "PERFDK.ACTION";
    // sprk_eventstatus choice and its statuscode (state 0 only, so it is valid on create).
    public const int StatusOpen = 1, StatusCompleted = 2, StatusOnHold = 4;
    public static readonly Dictionary<int, int> StatusCodeOf = new() { [1] = 659490001, [2] = 659490002, [4] = 659490006 };
    public const int PriorityNormal = 100000001;

    private static uint Fnv(string s)
    {
        var h = 2166136261u;
        foreach (var c in s) { h ^= c; h *= 16777619u; }
        return h;
    }

    private static DateTime Day(DateTime asOf, int offsetDays) => DateTime.SpecifyKind(asOf.Date.AddDays(offsetDays), DateTimeKind.Utc);

    private static void Stamp(Entity e) => e[Names.OverriddenCreatedOn] = Names.OverriddenCreatedOnValue;

    public static Entity Family(LoadPlan plan, int f)
    {
        var e = new Entity(Names.Family, plan.FamilyIdOf(f));
        e["sprk_name"] = plan.FamilyName(f);
        e["sprk_iptype"] = new OptionSetValue(plan.RightKind(Math.Min(f * LoadPlan.RightsPerFamily, Math.Max(0, plan.RightsForNames - 1))).IpTypeCode);
        e[Names.SourceSystem] = Tag.SourceSystem(plan.Run);
        e[Names.SourceId] = LoadPlan.FamilySourceId(f);
        Stamp(e);
        return e;
    }

    public static Entity Right(LoadPlan plan, int r)
    {
        var (type, code, state) = plan.RightKind(r);
        var h = Fnv($"R{r}");
        var e = new Entity(Names.Right, plan.RightIdOf(r));
        e["sprk_name"] = plan.RightName(r);
        e["sprk_iptype"] = new OptionSetValue(code);
        e["sprk_familyid"] = new EntityReference(Names.Family, plan.FamilyIdOf(r / LoadPlan.RightsPerFamily));
        e[Names.SourceSystem] = Tag.SourceSystem(plan.Run);
        e[Names.SourceId] = LoadPlan.RightSourceId(r);
        e["sprk_officestatuscode"] = state;
        e["sprk_officestatustext"] = $"Synthetic {type} {state}";
        e["sprk_filingdate"] = Day(plan.AsOf, -(int)(h % 3650) - 30);
        if (state != "CLOSED")
        {
            e["sprk_expirydate"] = Day(plan.AsOf, 365 + (int)(h % 3000));
            e["sprk_nextrenewaldate"] = Day(plan.AsOf, (int)(h % 700));
        }
        Stamp(e);
        return e;
    }

    /// <summary>
    /// A synthetic sprk_event of kind A (Action), T (open Task), C (closed Task) or D (old-docket row). No lookup, no sprk_source, no stamp.
    /// A: completed history with a base date. T: open, due from 30 days past to about two years ahead (about 4 percent past due). C: completed, past due date.
    /// D: On Hold (so a status = Open sweep sees only the open Tasks).
    /// </summary>
    public static Entity Event(LoadPlan plan, char kind, int i)
    {
        var h = Fnv($"{kind}{i}");
        var e = new Entity(Names.Event, plan.EventIdOf(kind, i));
        e[Names.EventName] = plan.EventName(kind, i);
        e["sprk_priority"] = new OptionSetValue(PriorityNormal);
        switch (kind)
        {
            case 'A':
                e["sprk_eventtypecode"] = ActionTypeCode;
                SetStatus(e, StatusCompleted);
                e["sprk_basedate"] = Day(plan.AsOf, -(int)(h % 1800));
                break;
            case 'T':
                e["sprk_eventtypecode"] = TaskTypeCode;
                SetStatus(e, StatusOpen);
                e["sprk_basedate"] = Day(plan.AsOf, -(int)(h % 400));
                e["sprk_duedate"] = Day(plan.AsOf, -30 + (int)(h % 750));
                break;
            case 'C':
                e["sprk_eventtypecode"] = TaskTypeCode;
                SetStatus(e, StatusCompleted);
                e["sprk_basedate"] = Day(plan.AsOf, -(int)(h % 1800) - 60);
                e["sprk_duedate"] = Day(plan.AsOf, -(int)(h % 1800) - 30);
                e["sprk_completeddate"] = Day(plan.AsOf, -(int)(h % 1800) - 31);
                break;
            case 'D':
                e["sprk_eventtypecode"] = TaskTypeCode;
                SetStatus(e, StatusOnHold);
                e["sprk_basedate"] = Day(plan.AsOf, -(int)(h % 400));
                e["sprk_duedate"] = Day(plan.AsOf, -30 + (int)(h % 750));
                break;
            default: throw new ArgumentException($"Unknown event kind '{kind}'.");
        }
        Stamp(e);
        return e;
    }

    /// <summary>An M3 write row: Task-shaped (open, due date, base date, priority), tagged by name, no lookup and no stamp.</summary>
    public static Entity M3Task(string run, string cell, int i, DateTime asOf)
    {
        var h = Fnv($"{cell}{i}");
        var e = new Entity(Names.Event, GuidV5.For(run, $"M3:{cell}:{i}"));
        e[Names.EventName] = $"{Tag.Prefix(run)}M3-{cell}-{i:D7}";
        e["sprk_eventtypecode"] = TaskTypeCode;
        e["sprk_priority"] = new OptionSetValue(PriorityNormal);
        SetStatus(e, StatusOpen);
        e["sprk_basedate"] = Day(asOf, -(int)(h % 400));
        e["sprk_duedate"] = Day(asOf, -30 + (int)(h % 750));
        Stamp(e);
        return e;
    }

    private static void SetStatus(Entity e, int status)
    {
        e["sprk_eventstatus"] = new OptionSetValue(status);
        e["statuscode"] = new OptionSetValue(StatusCodeOf[status]);
    }

    public static IEnumerable<Entity[]> Batches(int count, int size, Func<int, Entity> build)
    {
        for (var start = 0; start < count; start += size)
        {
            var n = Math.Min(size, count - start);
            var batch = new Entity[n];
            for (var k = 0; k < n; k++) batch[k] = build(start + k);
            yield return batch;
        }
    }
}

/// <summary>One cell of the M3 matrix.</summary>
internal sealed record M3Cell(string Path, int Size, int Dop, int Rows)
{
    public string Id => $"{Path[..2]}{Size}d{Dop}";
    public int Batches => (Rows + Size - 1) / Size;
}

internal static class M3Plan
{
    public static readonly string[] AllPaths = { "single", "executemultiple", "createmultiple", "upsertmultiple" };

    /// <summary>
    /// The matrix. single ignores size (one row per request). A batch cell writes max(rowsPerCell, size x dop) rows so every worker sends a
    /// batch, capped at maxCellRows; a cell that needs more than the cap is skipped (it is listed in <paramref name="skipped"/>).
    /// </summary>
    public static List<M3Cell> Build(IEnumerable<string> paths, int[] sizes, int[] dops, int rowsPerCell, int maxCellRows, out List<string> skipped)
    {
        skipped = new List<string>();
        var cells = new List<M3Cell>();
        foreach (var path in paths)
        {
            if (!AllPaths.Contains(path)) throw new ArgumentException($"Unknown path '{path}': {string.Join(", ", AllPaths)}.");
            foreach (var size in path == "single" ? new[] { 1 } : sizes)
                foreach (var dop in dops)
                {
                    var rows = Math.Max(rowsPerCell, size * dop);
                    if (rows > maxCellRows) { skipped.Add($"{path} size {size} dop {dop}: needs {rows} rows, cap {maxCellRows}"); continue; }
                    cells.Add(new M3Cell(path, size, dop, rows));
                }
        }
        return cells;
    }
}

/// <summary>The M8 throwaway tables and their shape (delivery log and import staging in one: one row shape for both table types).</summary>
internal static class M8Tables
{
    public const string Elastic = "sprk_perfdk_elastic";
    public const string Standard = "sprk_perfdk_standard";
    public static string Pk(string table) => table + "id";

    public static Entity Row(string run, string table, string partition, int i, DateTime asOf, int? ttlSeconds, bool withOverride = true)
    {
        var e = new Entity(table, GuidV5.For(run, $"M8:{table}:{i}"));
        e["sprk_name"] = $"{Tag.Prefix(run)}M8-{(table == Elastic ? "E" : "S")}-{i:D7}";
        e["sprk_runkey"] = Tag.SourceSystem(run);
        e["sprk_assetkey"] = $"R{i % 100000:D7}";
        e["sprk_itemkey"] = $"I{i:D9}";
        e["sprk_channel"] = i % 3;
        e["sprk_status"] = i % 5;
        e["sprk_deliveredon"] = DateTime.SpecifyKind(asOf.Date.AddMinutes(i % 1440), DateTimeKind.Utc);
        e["sprk_payload"] = $"synthetic payload {i % 1000} for the perf harness";
        if (partition != "none") e["partitionid"] = $"d{asOf.AddDays(i % 10):yyyyMMdd}";
        if (ttlSeconds is { } ttl) e["ttlinseconds"] = ttl;
        if (withOverride) e[Names.OverriddenCreatedOn] = Names.OverriddenCreatedOnValue;
        return e;
    }
}
