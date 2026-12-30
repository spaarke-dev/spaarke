namespace Sprk.Onboarding.Job.Mapping.Transforms;

/// <summary><c>trim(column)</c>: the text without the white space around it.</summary>
internal sealed class TrimFunction() : TextFunction("trim")
{
    protected override string Change(string text) => text.Trim();
}
