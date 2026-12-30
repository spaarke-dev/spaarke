using Spaarke.Rules.Model;

namespace Spaarke.Rules.SignalMap;

/// <summary>
/// A signal-map entry matched by a regular expression instead of by its <see cref="SignalMapEntry.MatchMode"/> (a code or form
/// number family such as <c>PCT/ISA/2[0-9][0-9]</c>). The signal-map schema has no regular expressions by design, so these rules
/// do not come from a signal-map file: the host supplies them next to the loaded maps. The entry gives everything but the match
/// (kind, tier, scope, dates, Action type, base date, trust); the pattern replaces the entry's value. Every pattern runs under a
/// match timeout; a timeout makes the signal unresolved (fail closed), never an exception.
/// </summary>
/// <param name="Entry">The entry the pattern stands for. Its <see cref="SignalMapEntry.Value"/> is a label only.</param>
/// <param name="Pattern">A .NET regular expression, searched (not anchored) in the trimmed signal text. Anchor it with <c>^</c> and <c>\z</c> to match the whole value.</param>
public sealed record SignalPatternRule(SignalMapEntry Entry, string Pattern);
