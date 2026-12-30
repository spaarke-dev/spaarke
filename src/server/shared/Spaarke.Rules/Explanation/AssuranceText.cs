using Spaarke.Rules.Model;

namespace Spaarke.Rules.Explanation;

/// <summary>
/// The assurance tier as the reader sees it (spec FR-12, owner directive A1): every R1 rule is a draft, and a draft is never
/// labelled verified. The three tiers differ in where the draft came from, not in how far it is trusted.
/// </summary>
public static class AssuranceText
{
    /// <summary>
    /// The label every explanation of an R1 rule carries. ASCII on purpose (the same text the POMLs, the content files and the
    /// migration reports use), so a consumer can match it as a plain string on any host and in any encoding.
    /// </summary>
    public const string NotVerified = "draft - not counsel-verified";

    /// <summary>
    /// The tier line text: <see cref="NotVerified"/>, then where the draft came from.
    /// </summary>
    /// <exception cref="ExplanationException"><paramref name="tier"/> is not one of the three draft tiers. A value that cannot be read as a tier is refused, never shown as verified.</exception>
    public static string For(ContentAssurance tier) => tier switch
    {
        ContentAssurance.MigratedDraft => NotVerified + " (migrated-draft: assembled by the migration tool from legacy rules)",
        ContentAssurance.HeliosDraft => NotVerified + " (helios-draft: assembled from Helios seed data)",
        ContentAssurance.AuthoredDraft => NotVerified + " (authored-draft: newly written)",
        _ => throw new ExplanationException("The assurance tier is not one of migrated-draft, helios-draft or authored-draft; refusing to explain the rule without a tier."),
    };

    internal static string Require(ContentAssurance? tier, string subject) =>
        tier is { } value
            ? For(value)
            : throw new ExplanationException("No assurance tier is known for " + subject + "; refusing to explain it without one (it is never shown as verified).");
}
