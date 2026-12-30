using System.Text.Json.Nodes;

namespace Sprk.Onboarding.Job.Stages.Validate.EnvironmentChecks;

/// <summary>
/// What a check of the environment found: its gaps, and the questions that got no whole answer. A question without an answer is never read as
/// "nothing found", and never ends the run: the report says what could not be checked, and the load refuses.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="ReportList"/>. Extension: it holds entries, not a verdict.
/// Cost of doing nothing: the two checks of the environment treat a failed read differently.</remarks>
internal sealed class EnvironmentFindings
{
    /// <summary>Everything was read and nothing is wrong.</summary>
    public const string Passed = "passed";

    /// <summary>Something is wrong; <see cref="NotChecked"/> comes before it.</summary>
    public const string Gaps = "gaps";

    /// <summary>A question got no whole answer.</summary>
    public const string NotChecked = "could not be checked";

    // Sorted, because Dataverse answers in any order and the report's bytes are hashed. A thing found twice is one entry.
    private readonly SortedSet<string> _gaps = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _unread = new(StringComparer.Ordinal);

    public string State => _unread.Count > 0 ? NotChecked : _gaps.Count > 0 ? Gaps : Passed;

    /// <summary>Adds a gap under a stable code; a fact without a value is left out.</summary>
    public void Gap(string code, params (string Member, string? Value)[] facts)
    {
        _gaps.Add(Entry("code", code, facts));
    }

    public void Unread(string what, string why)
    {
        _unread.Add(Entry("what", what, [("why", why)]));
    }

    /// <summary>Asks one question. When it fails, the failure is noted by its type and the answer is null.</summary>
    public async Task<T?> AskAsync<T>(string what, Func<Task<T>> question, CancellationToken ct) where T : class
    {
        try
        {
            return await question().ConfigureAwait(false) ?? throw new InvalidDataException("No answer.");
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            Unread(what, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>The state, the gaps and the open questions, then <paramref name="content"/>.</summary>
    public JsonObject ToJson(params (string Member, JsonNode? Value)[] content)
    {
        var section = new JsonObject { ["state"] = State, ["gaps"] = Listed(_gaps), ["unread"] = Listed(_unread) };
        foreach (var (member, value) in content)
        {
            section[member] = value;
        }

        return section;
    }

    private static JsonObject Listed(SortedSet<string> entries)
    {
        var list = new ReportList();
        foreach (var entry in entries)
        {
            list.Add(JsonNode.Parse(entry));
        }

        return list.ToJson();
    }

    private static string Entry(string member, string value, (string Member, string? Value)[] facts)
    {
        var entry = new JsonObject { [member] = value };
        foreach (var fact in facts.Where(fact => fact.Value is not null))
        {
            entry[fact.Member] = fact.Value;
        }

        return entry.ToJsonString();
    }
}
