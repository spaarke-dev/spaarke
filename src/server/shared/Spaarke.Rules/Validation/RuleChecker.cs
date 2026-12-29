using System.Globalization;
using Spaarke.Rules.Model;

namespace Spaarke.Rules.Validation;

/// <summary>
/// One validation run over one loaded <see cref="RuleDocument"/>. The passes are in the partial files (header, formula, match,
/// closed right, blocks, outcomes); this file holds the shared state and the helpers every pass uses. Internal: callers use <see cref="RuleValidator"/>.
/// </summary>
internal sealed partial class RuleChecker
{
    private readonly RuleDocument _doc;
    private readonly RuleValidationContext _ctx;
    private readonly List<RuleDiagnostic> _findings = [];
    private readonly HashSet<string> _missingData = new(StringComparer.Ordinal);
    private readonly HashSet<string> _memberKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _groupCodes = new(StringComparer.Ordinal);
    private readonly bool _docketing;

    /// <summary>The trigger Action types the catalog defines, in the order the trigger names them.</summary>
    private readonly List<CatalogActionType> _triggerActions = [];

    internal RuleChecker(RuleDocument doc, RuleValidationContext ctx)
    {
        _doc = doc;
        _ctx = ctx;
        _docketing = doc.Domain.Equals(RuleDomainName.Docketing);
    }

    internal IReadOnlyList<RuleDiagnostic> Run()
    {
        var unknownDomain = ReportMarkers();
        if (unknownDomain)
        {
            // Every other check is written for a known domain's vocabulary; against an unknown one they would only add noise.
            return _findings;
        }

        CheckHeader();
        CheckRuleTypeParts();
        CheckMatch();
        CheckClosedRight();
        if (_doc.RuleType == RuleType.DeadlineFamily)
        {
            CheckMembersAndGroups();
        }

        if (_doc.RuleType == RuleType.Watch && _doc.Watch is { } watch)
        {
            CheckWatch(watch);
        }

        if (_doc.RuleType == RuleType.CycleSchedule && _doc.Cycle is { } cycle)
        {
            CheckCycle(cycle);
        }

        CheckOutcomes();
        CheckSources();
        return _findings;
    }

    /// <summary>Turns the model's markers (reserved names, open sets) into diagnostics. Returns true when the domain is unknown.</summary>
    private bool ReportMarkers()
    {
        var unknownDomain = false;
        foreach (var marker in RuleMarkers.Find(_doc))
        {
            var code = marker.Kind switch
            {
                RuleMarkerKind.ReservedOperator => DiagnosticCodes.ReservedOperator,
                RuleMarkerKind.ReservedAnchorKind => DiagnosticCodes.ReservedAnchorKind,
                RuleMarkerKind.ReservedOutcomeType => DiagnosticCodes.ReservedOutcomeType,
                RuleMarkerKind.UnknownDomain => DiagnosticCodes.UnknownDomain,
                RuleMarkerKind.UnknownTrigger => DiagnosticCodes.UnknownTrigger,
                _ => throw new InvalidOperationException("Unhandled marker kind " + marker.Kind + "."),
            };
            Add(code, ContentSeverity.Error, marker.Pointer, marker.Message, marker.Name);
            unknownDomain |= marker.Kind == RuleMarkerKind.UnknownDomain;
        }

        return unknownDomain;
    }

    // ── Emitting ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    private void Error(string code, string pointer, string message, string? value = null) =>
        Add(code, ContentSeverity.Error, pointer, message, value);

    private void Add(string code, ContentSeverity severity, string pointer, string message, string? value = null) =>
        _findings.Add(new RuleDiagnostic(code, severity, _doc.RuleKey, pointer, message, value, _ctx.Source));

    private static string Num(int index) => index.ToString(CultureInfo.InvariantCulture);

    private static string Child(string pointer, string name) => pointer + "/" + name;

    private static string Item(string pointer, int index) => pointer + "/" + Num(index);

    private static string Shorten(string text) => text.Length <= 80 ? text : text[..80] + "...";

    // ── Patterns, limits, uniqueness ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Reports <see cref="DiagnosticCodes.PatternViolation"/> and returns false when <paramref name="value"/> does not match.</summary>
    private bool Matches(string value, ContentPattern pattern, string pointer, string field)
    {
        if (pattern.IsMatch(value))
        {
            return true;
        }

        Error(
            DiagnosticCodes.PatternViolation,
            pointer,
            field + " '" + Shorten(value) + "' does not match the " + pattern.Name + " pattern" + (pattern.MaxLength == int.MaxValue ? string.Empty : " (at most " + Num(pattern.MaxLength) + " characters)"),
            value);
        return false;
    }

    private void CheckCount(int count, int min, int max, string pointer, string what)
    {
        if (count < min || count > max)
        {
            Error(DiagnosticCodes.LimitViolation, pointer, what + " has " + Num(count) + " item(s); the schema allows " + Num(min) + " to " + Num(max));
        }
    }

    private void CheckLength(string value, int min, int max, string pointer, string what)
    {
        if (value.Length < min || value.Length > max)
        {
            Error(DiagnosticCodes.LimitViolation, pointer, what + " has " + Num(value.Length) + " character(s); the schema allows " + Num(min) + " to " + Num(max));
        }
    }

    private void CheckRange(long value, long min, long max, string pointer, string what)
    {
        if (value < min || value > max)
        {
            Error(
                DiagnosticCodes.LimitViolation,
                pointer,
                what + " is " + value.ToString(CultureInfo.InvariantCulture) + "; the schema allows " + min.ToString(CultureInfo.InvariantCulture) + " to " + max.ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Reports a duplicate at the second and later occurrence (uniqueItems).</summary>
    private void CheckUnique<T>(IReadOnlyList<T> items, string pointer, string what)
        where T : notnull
    {
        var seen = new HashSet<T>();
        for (var i = 0; i < items.Count; i++)
        {
            if (!seen.Add(items[i]))
            {
                var text = Convert.ToString(items[i], CultureInfo.InvariantCulture);
                Error(DiagnosticCodes.DuplicateValue, Item(pointer, i), what + " lists '" + text + "' more than once", text);
            }
        }
    }

    // ── References to reference data ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// At publish a reference whose reference data was not supplied cannot be checked, which is an error (once per kind of data).
    /// At load it is skipped. Returns true when the data is there.
    /// </summary>
    private bool Have(string kind, bool present, string pointer)
    {
        if (present)
        {
            return true;
        }

        if (_ctx.Stage == RuleValidationStage.Publish && _missingData.Add(kind))
        {
            Error(DiagnosticCodes.ReferenceDataMissing, pointer, "The " + kind + " was not supplied, so references to it cannot be checked; a publish needs it");
        }

        return false;
    }

    /// <summary>An Action type code: pattern, then existence in the catalog. Returns the Action type when it exists.</summary>
    private CatalogActionType? ActionCode(string value, string pointer, string field)
    {
        if (!Matches(value, ContentPatterns.DottedCode, pointer, field) || !Have("catalog", _ctx.Catalog is not null, pointer))
        {
            return null;
        }

        var found = _ctx.Catalog!.FindActionType(value);
        if (found is null)
        {
            Error(DiagnosticCodes.UnknownActionType, pointer, field + " '" + value + "' is not an Action type of the catalog release", value);
        }

        return found;
    }

    /// <summary>A Task type code: pattern, then existence in the catalog.</summary>
    private void TaskCode(string value, string pointer, string field)
    {
        if (!Matches(value, ContentPatterns.DottedCode, pointer, field) || !Have("catalog", _ctx.Catalog is not null, pointer))
        {
            return;
        }

        if (_ctx.Catalog!.FindTaskType(value) is null)
        {
            Error(DiagnosticCodes.UnknownTaskType, pointer, field + " '" + value + "' is not a Task type of the catalog release", value);
        }
    }

    /// <summary>A period parameter code: pattern, existence in the parameter sets, and the period type.</summary>
    private void ParamCode(string value, string pointer)
    {
        if (!Matches(value, ContentPatterns.DottedCode, pointer, "param") || !Have("parameter sets", _ctx.Parameters is not null, pointer))
        {
            return;
        }

        var definition = _ctx.Parameters!.Select(p => p.FindParameter(value)).FirstOrDefault(p => p is not null);
        if (definition is null)
        {
            Error(DiagnosticCodes.UnknownParameter, pointer, "param '" + value + "' is not a parameter of the release", value);
        }
        else if (definition.ValueType != ParametersValueType.Period)
        {
            Error(
                DiagnosticCodes.ParameterTypeMismatch,
                pointer,
                "param '" + value + "' is a " + definition.ValueType.ToString().ToLowerInvariant() + " parameter; an offset needs a period parameter",
                value);
        }
    }

    /// <summary>A reminder-set code: pattern, then existence in the parameter sets.</summary>
    private void ReminderSet(string value, string pointer)
    {
        if (!Matches(value, ContentPatterns.HyphenCode, pointer, "reminders") || !Have("parameter sets", _ctx.Parameters is not null, pointer))
        {
            return;
        }

        if (_ctx.Parameters!.All(p => p.FindReminderSet(value) is null))
        {
            Error(DiagnosticCodes.UnknownReminderSet, pointer, "reminders '" + value + "' is not a reminder set of the release", value);
        }
    }

    /// <summary>A calendar id: pattern, then existence in the supplied calendar ids. True when the id is a known calendar.</summary>
    private bool CalendarId(string value, string pointer)
    {
        if (!Matches(value, ContentPatterns.CalendarId, pointer, "calendar") || !Have("calendar list", _ctx.CalendarIds is not null, pointer))
        {
            return false;
        }

        if (!_ctx.CalendarIds!.Contains(value, StringComparer.Ordinal))
        {
            Error(DiagnosticCodes.UnknownCalendar, pointer, "calendar '" + value + "' is not a calendar of the release", value);
            return false;
        }

        return true;
    }

    /// <summary>
    /// A notificationFiction step's fiction exists in its (known) calendar. Calendar ids alone cannot check it: the calendar data
    /// is needed, and leaving it out at publish is <see cref="DiagnosticCodes.ReferenceDataMissing"/>.
    /// </summary>
    private void NotificationFictionRef(NotificationFictionStep step, string stepPointer)
    {
        var pointer = Child(stepPointer, "fiction");
        if (!Have("calendar set", _ctx.Calendars is not null, pointer))
        {
            return;
        }

        if (_ctx.Calendars!.Find(step.Calendar) is { } calendar && !calendar.DefinesNotificationFiction(step.Fiction))
        {
            Error(
                DiagnosticCodes.UnknownNotificationFiction,
                pointer,
                "fiction '" + step.Fiction + "' is not a notification fiction of calendar '" + step.Calendar + "'",
                step.Fiction);
        }
    }

    /// <summary>A member key used inside the rule: pattern, then existence among the rule's members.</summary>
    private void MemberRef(string value, string pointer, string field)
    {
        if (Matches(value, ContentPatterns.MemberKey, pointer, field) && !_memberKeys.Contains(value))
        {
            Error(DiagnosticCodes.UnknownMember, pointer, field + " '" + value + "' names no member of this rule", value);
        }
    }
}
