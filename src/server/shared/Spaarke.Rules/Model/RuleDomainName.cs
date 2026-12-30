using System.Text.Json.Serialization;

namespace Spaarke.Rules.Model;

/// <summary>
/// The domain of a rule (schema "domain"). An OPEN set (task 008, notes/todo-rules-fit.md TF-1): this build knows
/// <see cref="Docketing"/> only, but the model accepts any string, so a later domain (a to-do domain with its own pack) is additive.
/// An unknown value deserialises and gets a specific diagnostic from <see cref="RuleMarkers"/>; it never crashes the loader.
/// </summary>
/// <remarks>
/// Not the BFF's <c>RuleDomain</c> enum (<c>Sprk.Bff.Api/Services/Signals/RuleDomain.cs</c>, a Dataverse option value). This is the
/// schema's string, and the core cannot reference the BFF.
/// </remarks>
[JsonConverter(typeof(RuleDomainNameConverter))]
public readonly record struct RuleDomainName(string Value)
{
    /// <summary>US IP docketing, the only domain R1 evaluates.</summary>
    public static readonly RuleDomainName Docketing = new("Docketing");

    /// <summary>The domains this build can evaluate, in a fixed order.</summary>
    public static IReadOnlyList<RuleDomainName> Known { get; } = [Docketing];

    /// <summary>True when this build has a domain pack for the value (an ordinal, case-sensitive match).</summary>
    public bool IsKnown => Known.Contains(this);

    /// <summary>The specific diagnostic for an unknown domain; null when the domain is known.</summary>
    public string? UnknownDiagnostic =>
        IsKnown
            ? null
            : $"Unknown rule domain '{Value}'. This build knows: {string.Join(", ", Known.Select(d => d.Value))}. "
              + "A new domain needs its own domain pack (vocabulary, scope and facts) before its rules can load.";

    public override string ToString() => Value;
}
