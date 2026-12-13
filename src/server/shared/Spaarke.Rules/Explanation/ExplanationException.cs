namespace Spaarke.Rules.Explanation;

/// <summary>
/// The renderer refused to explain something: an assurance tier that is missing or not one of the three draft tiers, or a model type
/// it has no template for. It never renders a guess. A rule that cannot be explained is not shown as verified (FR-09, spec A1).
/// </summary>
public sealed class ExplanationException : Exception
{
    /// <summary>Creates the exception with a message that names what could not be explained.</summary>
    public ExplanationException(string message)
        : base(message)
    {
    }
}
