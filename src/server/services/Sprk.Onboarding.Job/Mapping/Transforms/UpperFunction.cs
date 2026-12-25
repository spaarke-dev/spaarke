namespace Sprk.Onboarding.Job.Mapping.Transforms;

/// <summary><c>upper(column)</c>: the text in upper case, by the invariant rules.</summary>
internal sealed class UpperFunction() : TextFunction("upper")
{
    protected override string Change(string text) => text.ToUpperInvariant();
}
