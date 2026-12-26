namespace Sprk.Onboarding.Job.Mapping.Transforms;

/// <summary>
/// <c>normalise_identifier(column)</c>: upper case with all white space removed, the matching form of a quoted number
/// (<c>docs/data-model/sprk_externalidentifier.md</c>, Normalization).
/// </summary>
internal sealed class NormaliseIdentifierFunction() : TextFunction("normalise_identifier")
{
    protected override string Change(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
}
