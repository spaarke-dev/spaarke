using NodaTime;
using NodaTime.Text;
using Spaarke.Rules.Dates;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;

namespace Spaarke.Rules.Timeline;

/// <summary>
/// One projection: the forward simulation of design 8.8 (spec FR-20, FR-37). It evaluates Actions that have not happened, and further
/// periods of the cycles they start, through <see cref="Evaluator.Evaluate"/>, the one public evaluation entry point, and reads the
/// plans it gets back as projected items. It writes nothing, stores nothing and has no path from an item to an intent.
/// </summary>
/// <remarks>
/// <para><b>Steps.</b> A step is one evaluation: an Action simulated (an expected Action, or a recorded Action that starts a cycle), or
/// one further period of a cycle. The first period of a cycle belongs to the step of the Action that starts it. The simulation stops at
/// <see cref="ProjectionSettings.MaxSteps"/> whatever the rules would go on to produce.</para>
/// <para><b>Starts, then rounds.</b> The starts run first: recorded Actions that start a cycle (by date, type and id), then the expected
/// Actions (by date and type). Then the cycles advance in rounds, one period each per round, in the order the cycles were found, so a
/// small step limit shows the early periods of every cycle rather than all the periods of the first.</para>
/// <para><b>Later periods.</b> The cycle's own period selection is the one place that knows which period comes next
/// (<c>CyclePlanner</c>, over the series <c>CycleSeries</c> builds), so a later period is found by evaluating the start Action again
/// with the renewal state a recorded period leaves: <c>lastRecordedPeriod</c> and <c>lastPaidPeriod</c> are the last period's last term,
/// no period is open. What else the right's state says stays as it is, so a period that is not payable is not shown. Each term
/// therefore counts from the base date (Q-109-1), the window opening is not rolled, and a series that was
/// abandoned or has ended plans nothing, with no second period calculator. Only the cycle rules of the slot and the field derivations
/// run for a later period.</para>
/// <para><b>Bounds.</b> A step is taken only while the step count is below the limit; a cycle advances only while its last period's due
/// date is within the horizon; an item is kept only when its own date is within the horizon. The loops are bounded by the step limit
/// (at most <see cref="ProjectionSettings.HardMaxSteps"/>).</para>
/// </remarks>
internal sealed class ProjectionRun
{
    private const string WindowOpenFact = "cycle.windowOpen";

    private readonly ProjectionContext _context;
    private readonly ProjectionSettings _settings;
    private readonly LocalDate _horizonEnd;
    private readonly List<CompiledRule> _rules;
    private readonly ActionRuleLookup _lookup;
    private readonly List<ProjectedItem> _items = [];
    private readonly List<ProjectedLeftOutTask> _leftOut = [];
    private readonly List<ProjectionDiagnostic> _diagnostics = [];
    private readonly SortedSet<string> _calendars = new(StringComparer.Ordinal);
    private readonly HashSet<string> _listed = new(StringComparer.Ordinal);
    private int _steps;
    private bool _limit;

    internal ProjectionRun(ProjectionContext context, ProjectionSettings settings, LocalDate horizonEnd)
    {
        _context = context;
        _settings = settings;
        _horizonEnd = horizonEnd;
        _rules = context.Rules
            .OrderBy(r => r.Document.RuleKey, StringComparer.Ordinal)
            .ThenBy(r => r.Document.Version)
            .ToList();
        _lookup = ActionRuleLookup.Build(_rules);
    }

    internal TimelineProjection Run()
    {
        var series = new List<Series>();
        foreach (var start in BuildStarts())
        {
            if (!TryStep())
            {
                break;
            }

            var plan = Evaluate(start.Action, start.Facts, start.Rules);
            Collect(start, plan, FirstTrigger(start), series, null);
        }

        // Further periods, one period of each cycle per round. The round count is bounded by the step limit: a round that takes no
        // step retires every cycle it visits, and every other round takes at least one.
        for (var round = 0; round < _settings.MaxSteps && !_limit && series.Any(s => s.Active); round++)
        {
            foreach (var cycle in series)
            {
                if (_limit)
                {
                    break;
                }

                Advance(cycle, series);
            }
        }

        if (NoRenewalRule() is { } noRenewalRule)
        {
            _diagnostics.Add(noRenewalRule);
        }

        if (_limit)
        {
            _diagnostics.Add(new ProjectionDiagnostic
            {
                Kind = ProjectionDiagnosticKind.StepLimitReached,
                Message = "The projection stopped after " + Number(_settings.MaxSteps) + " steps, the limit; later steps, or further periods of a cycle, may follow.",
            });
        }

        var (nextSteps, nextDiagnostics) = NextStepFinder.Find(_context);
        _diagnostics.AddRange(nextDiagnostics);
        _items.Sort(Compare);

        return new TimelineProjection
        {
            AsOf = _context.AsOf,
            HorizonEnd = _horizonEnd,
            MaxSteps = _settings.MaxSteps,
            StepsTaken = _steps,
            StepLimitReached = _limit,
            Release = _context.Settings.Release,
            EngineVersion = _context.Settings.EngineVersion,
            CalendarVersions = _calendars.ToList(),
            Items = _items,
            LeftOut = _leftOut.OrderBy(l => l.Item, Comparer<ProjectedItem>.Create(Compare)).ToList(),
            NextSteps = nextSteps,
            Diagnostics = _diagnostics,
        };
    }

    /// <summary>
    /// Said when no renewal rule is found for a patent right that is pending or in force, or whose lifecycle is not known (task 405am). Not said with a renewal
    /// period projected, with the renewal scope off, without a known office or filing type, or for a filing type that owes no renewal fee. The note speaks of what
    /// was found for the reader.
    /// </summary>
    private ProjectionDiagnostic? NoRenewalRule()
    {
        if (_items.Any(item => item.Kind == ProjectedItemKind.RenewalPeriod)
            || Code("asset.ipType") != ContentEnumNames.ToSchemaName(ContentIpType.Patent)
            || Code("asset.office.st3Code") is not { } office
            || Code("asset.filingType.code") is not { } filingType
            || ExpectedRenewal.FilingTypesWithoutRenewalFee.ContainsKey(filingType)
            || Code(CyclePlanner.ScopeFact) == CyclePlanner.ScopeOffCode
            || Code(ExpectedRenewal.LifecycleFact) is not (null or ExpectedRenewal.PendingCode or ExpectedRenewal.InForceCode)
            || !ExpectedRenewal.NoRuleApplies(ExpectedRenewal.For(_context)))
        {
            return null;
        }

        return new ProjectionDiagnostic
        {
            Kind = ProjectionDiagnosticKind.NoRenewalRule,
            Message = "No renewal rule was found for this right (" + office + ", " + filingType + "), so no renewal dates are projected. Please check with the office whether a renewal fee is due.",
        };

        string? Code(string fact) => _context.Facts.TryGet(fact, out var value) ? value.Text : null;
    }

    // ── starts ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private List<Start> BuildStarts()
    {
        var starts = new List<Start>();

        // Recorded Actions that start a cycle. Everything else they triggered already exists as real Tasks.
        var cycleRules = _rules.Where(IsCycleRule).ToList();
        var openPeriod = OpenPeriod();
        foreach (var action in _context.RecordedActions
            .Where(a => cycleRules.Any(r => r.Document.RuleType == RuleType.CycleSchedule && RuleMatcher.Triggers(r.Document, a.TypeCode)))
            .OrderBy(a => a.BaseDate)
            .ThenBy(a => a.TypeCode, StringComparer.Ordinal)
            .ThenBy(a => a.ActionId, StringComparer.Ordinal))
        {
            starts.Add(new Start
            {
                Origin = ProjectedTriggerOrigin.RecordedAction,
                Action = action,
                Facts = _context.Facts,
                Rules = _lookup.For(action.TypeCode, [], []).Where(IsCycleRule).ToList(),
                Basis = ProjectedDateBasis.Computed,
                OpenPeriod = openPeriod,
            });
        }

        // Expected Actions, nearest first.
        var expected = new List<Start>();
        foreach (var spec in _settings.Expectations)
        {
            if (Expected(spec) is { } start)
            {
                expected.Add(start);
            }
        }

        starts.AddRange(expected
            .OrderBy(s => s.Action.BaseDate)
            .ThenBy(s => s.Action.TypeCode, StringComparer.Ordinal));
        return starts;
    }

    private static bool IsCycleRule(CompiledRule rule) => rule.Document.RuleType is RuleType.CycleSchedule or RuleType.FieldDerivation;

    private Start? Expected(ExpectedActionSpec spec)
    {
        var facts = _context.Facts;
        if (spec.WhenStageCodes.Count > 0)
        {
            if (!facts.TryGet(CyclePlanner.StageFact, out var stage) || stage.Kind == FactKind.Null)
            {
                // A right with no stage cannot be said to be at one: reported, not skipped as "decided".
                _diagnostics.Add(Missing(spec, CyclePlanner.StageFact));
                return null;
            }

            if (stage.Kind != FactKind.Text || !spec.WhenStageCodes.Contains(stage.Text!, StringComparer.Ordinal))
            {
                return null; // decided: the right is not at a stage where this Action is expected
            }
        }

        // A milestone the right already holds (review R4b-2): recorded data wins. The Action is simulated on the recorded date, so the
        // evaluator's milestone overlay writes the value the right holds rather than the estimate, and what it derives is Computed.
        // Like a recorded start it carries the right's open renewal period (R4c-4): that period's Tasks exist, so it is not projected
        // again; its later periods are. (Skipping the expectation instead would lose the periods of a right with no renewal row yet.)
        if (_context.Catalog?.FindActionType(spec.ActionTypeCode) is { Kind: CatalogActionKind.Milestone, RecordsFact: { } recordsFact }
            && facts.TryGet(recordsFact, out var held)
            && held.Kind != FactKind.Null)
        {
            if (held.Date is not { } recordedDate)
            {
                _diagnostics.Add(Defect(spec, "The fact " + recordsFact + " that " + spec.ActionTypeCode + " records is not a date, so the Action cannot be projected."));
                return null;
            }

            _diagnostics.Add(new ProjectionDiagnostic
            {
                Kind = ProjectionDiagnosticKind.ExpectedMilestoneRecorded,
                Message = spec.ActionTypeCode + " is expected, but the date it records (" + recordsFact + ") is already recorded as " + Iso(recordedDate) + ": the projection uses the recorded date, not the estimate.",
                ActionTypeCode = spec.ActionTypeCode,
            });
            return recordedDate > _horizonEnd ? null : NewStart(spec, recordedDate, ProjectedDateBasis.Computed, OpenPeriod());
        }

        if (!facts.TryGet(spec.AnchorFact, out var anchor) || anchor.Kind == FactKind.Null)
        {
            _diagnostics.Add(Missing(spec, spec.AnchorFact));
            return null;
        }

        if (anchor.Date is not { } anchorDate)
        {
            _diagnostics.Add(Defect(spec, "The fact " + spec.AnchorFact + " is not a date, so the expected date of " + spec.ActionTypeCode + " cannot be computed."));
            return null;
        }

        LocalDate date;
        try
        {
            date = DateOperators.Plus(anchorDate, spec.Lag);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException)
        {
            // NodaTime reports a date past its calendar bounds as an overflow (months and years) or an out-of-range argument (days).
            _diagnostics.Add(Defect(spec, "The expected date of " + spec.ActionTypeCode + " (" + Iso(anchorDate) + " plus " + spec.Lag.ToString() + ") is outside the dates that can be represented."));
            return null;
        }

        if (date < _context.AsOf)
        {
            _diagnostics.Add(new ProjectionDiagnostic
            {
                Kind = ProjectionDiagnosticKind.ExpectedDateElapsed,
                Message = spec.ActionTypeCode + " was expected on " + Iso(date) + ", before the as-of date " + Iso(_context.AsOf) + ", and is not recorded: its estimate is stale, so nothing is projected from it.",
                ActionTypeCode = spec.ActionTypeCode,
            });
            return null;
        }

        if (date > _horizonEnd)
        {
            return null; // decided: beyond the horizon
        }

        return NewStart(spec, date, ProjectedDateBasis.Estimated, null);
    }

    /// <summary>The right's open renewal period (<c>asset.renewal.openPeriodNumber</c>), or null when it has none.</summary>
    private long? OpenPeriod() =>
        _context.Facts.TryGet(CyclePlanner.OpenPeriodFact, out var open) && open.Kind == FactKind.Integer ? open.Integer : null;

    /// <summary>
    /// The simulated start of an expected Action on <paramref name="date"/>, with the code facts it sets. <paramref name="openPeriod"/>
    /// is the right's open renewal period for a start on a recorded milestone date, null for an estimate.
    /// </summary>
    private Start NewStart(ExpectedActionSpec spec, LocalDate date, ProjectedDateBasis basis, long? openPeriod)
    {
        var codes = spec.SetsCodes
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new KeyValuePair<string, FactValue>(pair.Key, FactValue.OfText(pair.Value)))
            .ToList();
        return new Start
        {
            Origin = ProjectedTriggerOrigin.ExpectedAction,
            Action = new EvaluationAction { ActionId = "projected:" + spec.ActionTypeCode, TypeCode = spec.ActionTypeCode, BaseDate = date },
            Facts = Overlay(_context.Facts, codes),
            Rules = _lookup.For(spec.ActionTypeCode, [], []),
            Basis = basis,
            OpenPeriod = openPeriod,
        };
    }

    // ── steps ──────────────────────────────────────────────────────────────────────────────────────────────────────

    private bool TryStep()
    {
        if (_steps >= _settings.MaxSteps)
        {
            _limit = true;
            return false;
        }

        _steps++;
        return true;
    }

    private OutcomePlan Evaluate(EvaluationAction action, FactSnapshot facts, IReadOnlyList<CompiledRule> rules) =>
        Evaluator.Evaluate(new EvaluationContext
        {
            Action = action,
            Facts = facts,
            Rules = rules,
            Calendars = _context.Calendars,
            Parameters = _context.Parameters,
            Settings = _context.Settings,
            AsOf = _context.AsOf,
            CalendarKnownAt = _context.CalendarKnownAt,
            OpenBlocks = [],
            LeftOut = [],
            Catalog = _context.Catalog,
        });

    /// <summary>The next period of a cycle: its start Action again, with the renewal state its last period leaves.</summary>
    private void Advance(Series cycle, List<Series> all)
    {
        if (!cycle.Active)
        {
            return;
        }

        if (cycle.LastDue > _horizonEnd)
        {
            cycle.Active = false; // nothing is projected beyond the horizon, and a later period is later still
            return;
        }

        if (!TryStep())
        {
            return;
        }

        var last = FactValue.OfInteger(cycle.LastThrough);
        var facts = Overlay(cycle.Start.Facts,
        [
            new KeyValuePair<string, FactValue>(CyclePlanner.LastRecordedFact, last),
            new KeyValuePair<string, FactValue>(CyclePlanner.LastPaidFact, last),
            new KeyValuePair<string, FactValue>(CyclePlanner.OpenPeriodFact, FactValue.Null),
        ]);
        var plan = Evaluate(cycle.Start.Action, facts, cycle.Rules);

        var next = plan.Intents
            .OfType<RaiseRenewalIntent>()
            .Where(r => string.Equals(SlotOf(r.Rule), cycle.Slot, StringComparison.Ordinal))
            .OrderBy(r => r.PeriodNumber)
            .FirstOrDefault();
        if (next is null)
        {
            // The series has ended (or was abandoned), or the plan says why it cannot go on (a missing fact, a date outside the calendar).
            Absorb(plan, cycle.Start);
            cycle.Active = false;
            return;
        }

        if (next.PeriodNumber <= cycle.LastThrough)
        {
            Absorb(plan, cycle.Start);
            _diagnostics.Add(new ProjectionDiagnostic
            {
                Kind = ProjectionDiagnosticKind.ContentDefect,
                Message = "The cycle " + next.Rule.RuleKey + " planned period " + Number(next.PeriodNumber) + " after period " + Number(cycle.LastThrough) + " was recorded; it does not advance, so its later periods are not projected.",
                Step = _steps,
                ActionTypeCode = cycle.Start.Action.TypeCode,
                RuleKey = next.Rule.RuleKey,
            });
            cycle.Active = false;
            return;
        }

        var trigger = new ProjectedTrigger
        {
            Origin = ProjectedTriggerOrigin.PreviousPeriod,
            ActionTypeCode = cycle.CompletionActionCode,
            PreviousPeriodNumber = cycle.LastThrough,
        };
        Collect(cycle.Start, plan, trigger, all, cycle);
    }

    // ── reading plans ──────────────────────────────────────────────────────────────────────────────────────────────

    private void Collect(Start start, OutcomePlan plan, ProjectedTrigger trigger, List<Series> all, Series? continuing)
    {
        Absorb(plan, start);

        var raises = plan.Intents.OfType<RaiseRenewalIntent>().ToList();
        var leftOut = LeftOutOf(start, plan);
        foreach (var intent in plan.Intents)
        {
            switch (intent)
            {
                case CreateTaskIntent { EventKind: PlanEventKind.Task, DueDate: { } due } task:
                    var periodOfTask = raises.FirstOrDefault(r => SameRule(r.Rule, task.Rule));
                    if (IsReal(start, continuing, periodOfTask))
                    {
                        break;
                    }

                    if (!leftOut.TryGetValue(task.IntentId, out var by))
                    {
                        AddTask(start, task, due, periodOfTask, trigger);
                    }
                    else if (due <= _horizonEnd)
                    {
                        _leftOut.Add(new ProjectedLeftOutTask { Item = ItemOf(start, task, due, periodOfTask, trigger), ActionId = by.ActionId, Entry = by.Entry });
                    }

                    break;

                case RaiseRenewalIntent renewal:
                    if (!IsReal(start, continuing, renewal))
                    {
                        AddRenewal(start, renewal, trigger);
                    }

                    break;
            }
        }

        foreach (var raise in raises.OrderBy(r => r.Rule.RuleKey, StringComparer.Ordinal).ThenBy(r => r.PeriodNumber))
        {
            // Task 405c: the client does not renew this period, so the right lapses there: no later period follows it.
            var last = plan.Intents.OfType<CreateTaskIntent>().Any(t => t.ClosedOutcome is not null && SameRule(t.Rule, raise.Rule)
                && t.MemberKey.StartsWith(raise.MemberKey + "/", StringComparison.Ordinal));
            Track(start, raise, all, continuing, last);
        }
    }

    /// <summary>
    /// Task 408b-2: the Tasks of <paramref name="plan"/>, by intent id, that a person left out when recording the Action <paramref name="start"/> stands for. Only a start on the
    /// date a recorded Action of the type has stands for one; with more than one such Action, each of them left the Task out. <see cref="TaskChoices.Apply"/> decides.
    /// </summary>
    private Dictionary<string, (string ActionId, TaskChoiceEntry Entry)> LeftOutOf(Start start, OutcomePlan plan)
    {
        var none = new Dictionary<string, (string ActionId, TaskChoiceEntry Entry)>(StringComparer.Ordinal);
        if (_context.TaskChoices.Count == 0 || _context.RightId is not { } right || start.Basis != ProjectedDateBasis.Computed)
        {
            return none;
        }

        Dictionary<string, (string ActionId, TaskChoiceEntry Entry)>? all = null;
        foreach (var recorded in _context.RecordedActions
            .Where(a => string.Equals(a.TypeCode, start.Action.TypeCode, StringComparison.Ordinal) && a.BaseDate == start.Action.BaseDate)
            .OrderBy(a => a.ActionId, StringComparer.Ordinal))
        {
            var own = _context.TaskChoices.FirstOrDefault(c => string.Equals(c.ActionId, recorded.ActionId, StringComparison.Ordinal));
            var left = TaskChoices.Apply(plan, own is null ? null : own with { ActionId = plan.Source.ActionId }, right, firstRun: false).LeftOut
                .ToDictionary(l => l.Task.IntentId, l => (recorded.ActionId, l.Entry), StringComparer.Ordinal);
            all = all is null ? left : all.Where(pair => left.ContainsKey(pair.Key)).ToDictionary(StringComparer.Ordinal);
        }

        return all ?? none;
    }

    /// <summary>The calendars and the diagnostics of a simulated step.</summary>
    private void Absorb(OutcomePlan plan, Start start)
    {
        foreach (var calendar in plan.CalendarVersions)
        {
            _calendars.Add(calendar);
        }

        foreach (var diagnostic in plan.Diagnostics)
        {
            // A kind nobody classified is shown as a defect, never dropped (the test of the table fails first).
            if ((TimelineProjector.DiagnosticKinds.TryGetValue(diagnostic.Kind, out var known) ? known : ProjectionDiagnosticKind.ContentDefect) is not { } kind)
            {
                continue;
            }

            _diagnostics.Add(new ProjectionDiagnostic
            {
                Kind = kind,
                Message = diagnostic.Message,
                Step = _steps,
                ActionTypeCode = start.Action.TypeCode,
                RuleKey = diagnostic.RuleKey,
                MemberKey = diagnostic.MemberKey,
                MissingFacts = diagnostic.MissingFacts,
            });
        }
    }

    /// <summary>
    /// True for the period of a recorded cycle that the right already has open (<c>asset.renewal.openPeriodNumber</c>): its Tasks exist,
    /// so it is not projected. A later period is, because the open period's completion Action creates it. Only a start on recorded data
    /// carries the open period: a recorded Action, or an expected milestone whose date is already recorded (R4c-4); an estimate never.
    /// </summary>
    private static bool IsReal(Start start, Series? continuing, RaiseRenewalIntent? raise) =>
        continuing is null
        && start is { OpenPeriod: { } open }
        && raise is not null
        && raise.PeriodNumber <= open
        && open <= (raise.ThroughPeriodNumber ?? raise.PeriodNumber);

    private void AddTask(Start start, CreateTaskIntent task, LocalDate due, RaiseRenewalIntent? raise, ProjectedTrigger trigger)
    {
        if (due > _horizonEnd || AlreadyListed(ProjectedItemKind.Task, task.Rule, task.MemberKey, due))
        {
            return;
        }

        _items.Add(ItemOf(start, task, due, raise, trigger));
    }

    private ProjectedItem ItemOf(Start start, CreateTaskIntent task, LocalDate due, RaiseRenewalIntent? raise, ProjectedTrigger trigger) =>
        new()
        {
            Kind = ProjectedItemKind.Task,
            Rule = task.Rule,
            MemberKey = task.MemberKey,
            TypeCode = task.TypeCode,
            Date = due,
            ComputedDate = task.ComputedDate,
            RollReason = task.RollReason,
            FinalDueDate = task.FinalDueDate,
            TaskClass = task.TaskClass,
            ClosureGroup = task.ClosureGroup,
            ClosedOutcome = task.ClosedOutcome,
            Alternative = task.Alternative,
            PeriodNumber = raise?.PeriodNumber,
            DateBasis = start.Basis,
            Trigger = trigger,
            Step = _steps,
            Trace = task.Trace,
        };

    private void AddRenewal(Start start, RaiseRenewalIntent renewal, ProjectedTrigger trigger)
    {
        if (renewal.DueDate > _horizonEnd || AlreadyListed(ProjectedItemKind.RenewalPeriod, renewal.Rule, renewal.MemberKey, renewal.DueDate))
        {
            return;
        }

        _items.Add(new ProjectedItem
        {
            Kind = ProjectedItemKind.RenewalPeriod,
            Rule = renewal.Rule,
            MemberKey = renewal.MemberKey,
            Date = renewal.DueDate,
            PeriodNumber = renewal.PeriodNumber,
            Renewal = new ProjectedRenewal
            {
                ThroughPeriodNumber = renewal.ThroughPeriodNumber,
                PeriodKind = renewal.PeriodKind,
                BasisDate = renewal.BasisDate,
                BasisDateKind = renewal.BasisDateKind,
                GraceEnd = renewal.GraceEnd,
                InstructionDeadline = renewal.InstructionDeadline,
                WindowOpen = WindowOpen(renewal),
                PaidOtherChannel = renewal.PaidOtherChannel == true,
            },
            DateBasis = start.Basis,
            Trigger = trigger,
            Step = _steps,
            Trace = renewal.Trace,
        });
    }

    /// <summary>
    /// True when an item of the same rule version, member, kind and date is already listed: two Actions that start one cycle in the same
    /// state (a grant and a reinstatement, both recorded) would otherwise project every period twice. The first one found stays, and
    /// recorded Actions come before expected ones.
    /// </summary>
    private bool AlreadyListed(ProjectedItemKind kind, PlanRuleReference rule, string memberKey, LocalDate date) =>
        !_listed.Add(Number((int)kind) + "\u001f" + rule.RuleKey + "\u001f" + Number(rule.Version) + "\u001f" + memberKey + "\u001f" + Iso(date));

    /// <summary>The window opening the cycle evaluator records in the trace of the renewal (<c>cycle.windowOpen</c>); the intent has no field for it.</summary>
    private static LocalDate? WindowOpen(RaiseRenewalIntent renewal)
    {
        var text = renewal.Trace.Facts.FirstOrDefault(f => string.Equals(f.Name, WindowOpenFact, StringComparison.Ordinal))?.Value;
        return text is not null && LocalDatePattern.Iso.Parse(text) is { Success: true } parsed ? parsed.Value : null;
    }

    // ── cycles ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private void Track(Start start, RaiseRenewalIntent raise, List<Series> all, Series? continuing, bool last)
    {
        var through = raise.ThroughPeriodNumber ?? raise.PeriodNumber;
        var slot = SlotOf(raise.Rule);
        var cycle = continuing ?? all.FirstOrDefault(s => ReferenceEquals(s.Start, start) && string.Equals(s.Slot, slot, StringComparison.Ordinal));
        if (cycle is null)
        {
            // Another Action that starts the same cycle in the same state would only project its periods again.
            if (all.Any(s => string.Equals(s.Slot, slot, StringComparison.Ordinal) && s.LastThrough == through && s.LastDue == raise.DueDate))
            {
                return;
            }

            all.Add(new Series(
                start,
                slot,
                start.Rules.Where(r => r.Document.RuleType == RuleType.FieldDerivation
                    || (r.Document.RuleType == RuleType.CycleSchedule && string.Equals(r.Document.Slot, slot, StringComparison.Ordinal))).ToList())
            {
                LastThrough = through,
                LastDue = raise.DueDate,
                CompletionActionCode = CompletionActionOf(raise.Rule),
                Active = !last,
            });
            return;
        }

        if (last)
        {
            cycle.Active = false;
        }

        if (through > cycle.LastThrough)
        {
            cycle.LastThrough = through;
            cycle.LastDue = raise.DueDate;
            cycle.CompletionActionCode = CompletionActionOf(raise.Rule);
        }
    }

    private CompiledRule? FindRule(PlanRuleReference reference) =>
        _rules.FirstOrDefault(r => string.Equals(r.Document.RuleKey, reference.RuleKey, StringComparison.Ordinal) && r.Document.Version == reference.Version);

    private string SlotOf(PlanRuleReference reference) => FindRule(reference)?.Document.Slot ?? reference.RuleKey;

    /// <summary>The Action that completing the cycle's due Task records (the catalog's, for the outcome Completed): what creates the next period.</summary>
    private string? CompletionActionOf(PlanRuleReference reference) =>
        FindRule(reference)?.Document.Cycle?.DueTaskType is { } taskType
            ? _context.Catalog?.FindTaskType(taskType)?.FindOutcome(ContentCompletionOutcome.Completed)?.CompletionActionCode
            : null;

    private static bool SameRule(PlanRuleReference a, PlanRuleReference b) =>
        string.Equals(a.RuleKey, b.RuleKey, StringComparison.Ordinal) && a.Version == b.Version;

    private static ProjectedTrigger FirstTrigger(Start start) => new()
    {
        Origin = start.Origin,
        ActionTypeCode = start.Action.TypeCode,
        ActionDate = start.Action.BaseDate,
    };

    // ── helpers ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Date, then rule key, member key, rule version, kind and step: a total order, so the list is the same on every run.</summary>
    private static int Compare(ProjectedItem a, ProjectedItem b)
    {
        var result = a.Date.CompareTo(b.Date);
        if (result != 0)
        {
            return result;
        }

        result = string.CompareOrdinal(a.Rule.RuleKey, b.Rule.RuleKey);
        if (result != 0)
        {
            return result;
        }

        result = string.CompareOrdinal(a.MemberKey, b.MemberKey);
        if (result != 0)
        {
            return result;
        }

        result = a.Rule.Version.CompareTo(b.Rule.Version);
        if (result != 0)
        {
            return result;
        }

        result = a.Kind.CompareTo(b.Kind);
        return result != 0 ? result : a.Step.CompareTo(b.Step);
    }

    private static FactSnapshot Overlay(FactSnapshot facts, IReadOnlyList<KeyValuePair<string, FactValue>> values)
    {
        if (values.Count == 0)
        {
            return facts;
        }

        var map = new SortedDictionary<string, FactValue>(StringComparer.Ordinal);
        foreach (var name in facts.Names)
        {
            facts.TryGet(name, out var value);
            map[name] = value;
        }

        foreach (var (name, value) in values)
        {
            map[name] = value;
        }

        return FactSnapshot.Create(map, facts.Links);
    }

    private static ProjectionDiagnostic Missing(ExpectedActionSpec spec, string fact) => new()
    {
        Kind = ProjectionDiagnosticKind.MissingFact,
        Message = "Cannot project " + spec.ActionTypeCode + ": " + fact + " is missing.",
        ActionTypeCode = spec.ActionTypeCode,
        MissingFacts = [fact],
    };

    private static ProjectionDiagnostic Defect(ExpectedActionSpec spec, string message) => new()
    {
        Kind = ProjectionDiagnosticKind.ContentDefect,
        Message = message,
        ActionTypeCode = spec.ActionTypeCode,
    };

    private static string Iso(LocalDate date) => LocalDatePattern.Iso.Format(date);

    private static string Number(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Where a simulated Action comes from and what it reads.</summary>
    private sealed class Start
    {
        internal required ProjectedTriggerOrigin Origin { get; init; }

        internal required EvaluationAction Action { get; init; }

        internal required FactSnapshot Facts { get; init; }

        /// <summary>The rules this Action can reach (<see cref="ActionRuleLookup"/>); every period of its cycle is evaluated with them.</summary>
        internal required IReadOnlyList<CompiledRule> Rules { get; init; }

        internal required ProjectedDateBasis Basis { get; init; }

        /// <summary>The right's open renewal period (a start on recorded data), whose Tasks already exist; null when none or for an estimate.</summary>
        internal required long? OpenPeriod { get; init; }
    }

    /// <summary>One cycle being advanced: the last period projected and what the next evaluation needs.</summary>
    private sealed class Series(Start start, string slot, IReadOnlyList<CompiledRule> rules)
    {
        internal Start Start { get; } = start;

        internal string Slot { get; } = slot;

        internal IReadOnlyList<CompiledRule> Rules { get; } = rules;

        internal int LastThrough { get; set; }

        internal LocalDate LastDue { get; set; }

        internal string? CompletionActionCode { get; set; }

        internal bool Active { get; set; } = true;
    }
}
