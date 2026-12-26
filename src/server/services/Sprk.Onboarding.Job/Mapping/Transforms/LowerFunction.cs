namespace Sprk.Onboarding.Job.Mapping.Transforms;

/// <summary><c>lower(column)</c>: the text in lower case, by the invariant rules.</summary>
internal sealed class LowerFunction() : TextFunction("lower")
{
    protected override string Change(string text) => text.ToLowerInvariant();
}
