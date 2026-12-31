using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Dataverse.Invariants;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>
/// A validation report as it is shown to a person (spaarke-data-onboarding-r1 task 042, slice 4). It shows the parts it knows and leaves out
/// what they say about single records, people and the environment's set-up; <see cref="LeftOut"/> names all of that, because the approval is
/// for the whole report. A part it does not know is left out and named. A new part, or a new member shown, goes to unified access control
/// first.
/// </summary>
/// <param name="Report">The report as shown.</param>
/// <param name="MatchedNotShown">How many entries of its list of matched rows are not shown.</param>
/// <param name="LeftOut">What is not shown: <see cref="AlwaysLeftOut"/>, then the parts that are not known.</param>
internal sealed record OnboardingReportView(JsonObject Report, int MatchedNotShown, IReadOnlyList<string> LeftOut)
{
    /// <summary>The most values of one code list and outcome that are shown, and the most characters of a policy error's text.</summary>
    internal const int MaxValues = 200;

    /// <summary>The group of the source users who are shown without the reason, and of its counts.</summary>
    internal const string LookAt = "lookAtUserAndContact";

    private const string LookAtText = "These cannot be used as they are; look at the user and contact in Spaarke.";

    /// <summary>What no answer shows, whether or not this report has it.</summary>
    public static readonly IReadOnlyList<string> AlwaysLeftOut =
    [
        "profile.generic: the values of every column",
        "sections.dedupe: every recordId",
        "sections.dedupe: every state",
        "sections.dedupe: the reason in every cannotBeConfirmed",
        "sections.dedupe.droppedWithRecord.entries: every kind",
        "sections.dedupe.matched.entries: the entries that matchedNotShown counts; total counts them too",
        "sections: under findings of a table, the codes that lookAtUserAndContact counts together",
        "sections.environment.automations: everything but its state, the codes of its gaps and its counts",
        "sections.environment.role: everything but its state, the codes of its gaps and its counts",
        "sections.owners.tables: under noActingUser, the reasons that lookAtUserAndContact counts together",
        "sections.people: under causes and refused, the reasons that lookAtUserAndContact counts together",
        "sections.triggerPolicy: the text of an error after its first 200 characters",
        "sections.unmappedCodeValues: the values after the first 200 of a list and outcome; total counts them too",
        "sections.unresolvedUsers: the reasons of the users under lookAtUserAndContact",
    ];

    private static readonly HashSet<string> KnownMembers = new(StringComparer.Ordinal)
    {
        "schemaVersion", "batchId", "extractRunId", "mapRunId", "mappingVersion", "mappingHash", "blocked", "blockingChecks", "notBuilt", "notRun",
        "triggerPolicyHash", "fallbackTeam", "fallbackTeamPeople", "tables", "forTheApprover", "sections", "profile", "checkedAtVerify", "rowsCsv",
    };

    private static readonly HashSet<string> KnownSections = new(StringComparer.Ordinal)
    {
        "schema", UnmappedCodeValues, UnresolvedUsers, "volume", TriggerPolicy, "ownerAnswers", "referential", "sourceKeys", Dedupe, "plausibility",
        Owners, People, "invariants", "fieldMapping", Role, Automations,
    };

    /// <summary>
    /// The reasons that speak of the mapping, the environment or a match by key. Every other one is shown as <see cref="LookAt"/>: a code about
    /// a person's state, and <see cref="PersonAnswersContract.CauseRecordIncomplete"/>, which is about a record. That the group can stand for
    /// that one alone is no precedent for showing a code about a person. A new entry goes to unified access control first.
    /// </summary>
    private static readonly HashSet<string> ShownReasons = new(StringComparer.Ordinal)
    {
        "user-unmapped", "cause-unknown", "tied-by-key",
        PersonAnswersContract.CauseReadFailed, PersonAnswersContract.CauseReadUnproven, PersonAnswersContract.CauseConfiguration,
        "creator-blank", "creator-contact", "creator-departed", "creator-not-mapped", "creator-placeholder",
    };

    private const string UnmappedCodeValues = "unmappedCodeValues";
    private const string UnresolvedUsers = "unresolvedUsers";
    private const string TriggerPolicy = "triggerPolicy";
    private const string Dedupe = "dedupe";
    private const string Owners = "owners";
    private const string People = "people";
    private const string Role = "environment.role";
    private const string Automations = "environment.automations";
    private const string Generic = "generic";

    /// <summary>What the report shows of itself, or null when a part that is changed for showing does not have the form that the job writes: the
    /// report is then not shown at all. Changes <paramref name="report"/>.</summary>
    public static OnboardingReportView? Of(JsonObject report)
    {
        try
        {
            List<string> unknown = [.. KeepKnown(report, KnownMembers, string.Empty)];
            var sections = report["sections"]!.AsObject();
            var profile = report["profile"]!.AsObject();
            unknown.AddRange(KeepKnown(sections, KnownSections, "sections."));
            unknown.AddRange(KeepKnown(profile, [Generic], "profile."));

            Change(profile, Generic, WithoutValues);
            Change(sections, UnmappedCodeValues, WithFirstValues);
            Change(sections, UnresolvedUsers, WithReasonsShown);
            Change(sections, TriggerPolicy, WithShortErrors);
            Change(sections, Owners, owners => EachTable(owners, table => Fold(table, "noActingUser")));
            Change(sections, People, PeopleShown);
            Change(sections, Role, EnvironmentShown);
            Change(sections, Automations, EnvironmentShown);
            var hidden = 0;
            foreach (var section in sections.Select(section => section.Value).OfType<JsonObject>().Where(section => section["tables"] is JsonObject))
            {
                EachTable(section, FindingsShown);
            }

            Change(sections, Dedupe, dedupe =>
            {
                hidden = WithoutRecords(dedupe);
                return dedupe;
            });
            return new OnboardingReportView(report, hidden, [.. AlwaysLeftOut, .. unknown.Select(name => $"{name}: not known to this answer")]);
        }
        catch (Exception ex) when (ex is NullReferenceException or InvalidOperationException or FormatException or OverflowException)
        {
            return null;
        }
    }

    private static List<string> KeepKnown(JsonObject members, HashSet<string> known, string path)
    {
        List<string> unknown = [.. members.Select(member => member.Key).Where(name => !known.Contains(name)).Order(StringComparer.Ordinal)];
        unknown.ForEach(name => members.Remove(name));
        return unknown.ConvertAll(name => path + name);
    }

    private static void Change(JsonObject parts, string name, Func<JsonObject, JsonObject> change)
    {
        if (parts.TryGetPropertyValue(name, out var part))
        {
            parts[name] = change(part!.AsObject());
        }
    }

    // ---- the profile ----

    /// <summary>A profile that was too large stands there as its size and hash.</summary>
    private static JsonObject WithoutValues(JsonObject generic) => generic.ContainsKey("omitted")
        ? Only(generic, "omitted", "bytes", "sha256")
        : new JsonObject
        {
            ["sets"] = new JsonArray([.. generic["sets"]!.AsArray().Select(set =>
            {
                var shown = Only(set!.AsObject(), "key", "name", "rows", "errors");
                shown["columns"] = new JsonArray(
                    [.. set["columns"]!.AsArray().Select(column => Only(column!.AsObject(), "name", "nulls", "nullRate", "moreValues"))]);
                return shown;
            })]),
        };

    private static JsonObject Only(JsonObject part, params string[] members) =>
        new(members.Where(part.ContainsKey).Select(member => KeyValuePair.Create(member, part[member]?.DeepClone())));

    // ---- the code lists and the users ----

    private static JsonObject WithFirstValues(JsonObject lists)
    {
        foreach (var list in lists.Select(list => list.Value!.AsObject()).Where(list => list.ContainsKey("unmapped")))
        {
            foreach (var outcome in new[] { "unmapped", "defaulted" })
            {
                var entries = list[outcome]!["entries"]!.AsArray();
                while (entries.Count > MaxValues)
                {
                    entries.RemoveAt(entries.Count - 1);
                }
            }
        }

        return lists;
    }

    /// <summary>The validator's text may quote a member of the batch's policy request.</summary>
    private static JsonObject WithShortErrors(JsonObject policy)
    {
        foreach (var error in policy["errors"] is { } errors ? errors["entries"]!.AsArray() : [])
        {
            if ((string?)error!["reason"] is { Length: > MaxValues } reason)
            {
                error["reason"] = reason[..MaxValues];
            }
        }

        return policy;
    }

    private static JsonObject WithReasonsShown(JsonObject section)
    {
        var (total, users) = (0L, new List<JsonNode>());
        foreach (var (reason, list) in section.Where(member => member.Key is not ("guests" or "leftOut") && !ShownReasons.Contains(member.Key)).ToList())
        {
            total += list!["total"]!.GetValue<long>();
            foreach (var user in list["entries"]!.AsArray())
            {
                users.Add(Only(user!.AsObject(), "user", "count", "shortened"));
            }

            section.Remove(reason);
        }

        if (total > 0)
        {
            section[LookAt] = new JsonObject
            {
                ["what"] = LookAtText,
                ["total"] = total,
                ["entries"] = new JsonArray([.. users.OrderBy(user => (string?)user["user"], StringComparer.Ordinal)]),
            };
        }

        return section.ContainsKey("leftOut") ? Fold(section, "leftOut") : section;
    }

    private static JsonObject PeopleShown(JsonObject people) => EachTable(Fold(people, "causes"), table =>
    {
        if (table["columns"] is { } columns)
        {
            foreach (var column in columns.AsObject())
            {
                Fold(column.Value!.AsObject(), "refused");
            }
        }

        return table;
    });

    /// <summary>A table that is not a section of its own stands there as a word.</summary>
    private static JsonObject EachTable(JsonObject section, Func<JsonObject, JsonObject> change)
    {
        foreach (var table in section["tables"]!.AsObject().Select(table => table.Value).OfType<JsonObject>())
        {
            change(table);
        }

        return section;
    }

    /// <summary>Counts by reason: those that are not shown by themselves become one number.</summary>
    private static JsonObject Fold(JsonObject part, string member)
    {
        if (!part.TryGetPropertyValue(member, out var node))
        {
            return part;
        }

        var (shown, others) = (new JsonObject(), 0L);
        foreach (var (reason, count) in node!.AsObject())
        {
            if (ShownReasons.Contains(reason))
            {
                shown[reason] = count!.GetValue<long>();
            }
            else
            {
                others += count!.GetValue<long>();
            }
        }

        if (others > 0)
        {
            shown[LookAt] = others;
        }

        part[member] = shown;
        return part;
    }

    /// <summary>The findings of a table by field and code: the codes about a user or contact become one per field.</summary>
    private static JsonObject FindingsShown(JsonObject table)
    {
        if (table["findings"] is not JsonObject findings)
        {
            return table;
        }

        var entries = findings["entries"]!.AsArray();
        var folded = entries.Where(entry => IsAboutAPerson(entry!["code"]!.GetValue<string>())).ToList();
        foreach (var entry in folded)
        {
            entries.Remove(entry);
        }

        List<JsonNode> fields = [.. folded.GroupBy(entry => (string?)entry!["field"], StringComparer.Ordinal).Select(field => new JsonObject
        {
            ["code"] = LookAt,
            ["count"] = field.Sum(entry => entry!["count"]!.GetValue<long>()),
            ["field"] = field.Key,
        })];
        fields.ForEach(entries.Add);
        findings["total"] = findings["total"]!.GetValue<long>() - folded.Count + fields.Count;
        return table;
    }

    /// <summary>A list of findings holds codes of every kind, so here the codes that are not shown are told by their form.</summary>
    private static bool IsAboutAPerson(string code) => !ShownReasons.Contains(code)
        && (code.StartsWith("user-", StringComparison.Ordinal) || code.StartsWith("contact-", StringComparison.Ordinal)
            || code.StartsWith("creator-", StringComparison.Ordinal) || code == PersonAnswersContract.CauseRecordIncomplete);

    // ---- the environment ----

    private static JsonObject EnvironmentShown(JsonObject section)
    {
        var shown = new JsonObject { ["state"] = section["state"]!.GetValue<string>() };
        if (section["gaps"] is { } gaps)
        {
            var codes = gaps["entries"]!.AsArray().GroupBy(gap => gap!["code"]!.GetValue<string>(), StringComparer.Ordinal).OrderBy(code => code.Key, StringComparer.Ordinal);
            shown["gaps"] = new JsonObject
            {
                ["total"] = gaps["total"]!.GetValue<long>(),
                ["listedByCode"] = new JsonObject(codes.Select(code => KeyValuePair.Create(code.Key, (JsonNode?)code.Count()))),
            };
        }

        foreach (var list in new[] { "unread", "items", "notFound", "cloudFlows" })
        {
            if (section[list] is JsonObject part)
            {
                // The items stand under their ids.
                shown[list] = part["total"] is { } total ? total.GetValue<long>() : part.Count;
            }
        }

        if (section["microsoftSteps"] is { } steps)
        {
            shown["microsoftSteps"] = steps.GetValue<long>();
        }

        return shown;
    }

    // ---- existing records ----

    /// <returns>How many entries of the matched rows were taken out.</returns>
    private static int WithoutRecords(JsonObject dedupe)
    {
        var matched = Entries(dedupe, "matched");
        var hidden = matched.Where(entry => (string?)entry!["action"] == "refused").ToList();
        foreach (var entry in hidden)
        {
            matched.Remove(entry);
        }

        foreach (var entry in Entries(dedupe, "droppedWithRecord"))
        {
            entry!.AsObject().Remove("kind");
        }

        Strip(dedupe);
        return hidden.Count;
    }

    /// <summary>The entries of a list; none when the section has no such list, as one that did not run to its end.</summary>
    private static JsonArray Entries(JsonObject section, string list) =>
        section.TryGetPropertyValue(list, out var node) ? node!["entries"]!.AsArray() : [];

    private static void Strip(JsonNode? node)
    {
        switch (node)
        {
            case JsonArray items:
                foreach (var item in items)
                {
                    Strip(item);
                }

                break;
            case JsonObject members:
                members.Remove("recordId");
                members.Remove("state");
                if (members.ContainsKey("cannotBeConfirmed"))
                {
                    members["cannotBeConfirmed"] = true;
                }

                foreach (var member in members)
                {
                    Strip(member.Value);
                }

                break;
        }
    }
}
