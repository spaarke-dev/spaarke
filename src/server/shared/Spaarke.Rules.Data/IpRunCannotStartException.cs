namespace Spaarke.Rules.Data;

/// <summary>
/// A run over the IP rights ends before it reads one: something it has to know first was not proven, or not answered. <see cref="Code"/> says what. The text names tables,
/// columns and ids only.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> Existing: the readers of this library throw <see cref="InvalidOperationException"/> for one read that failed.
/// Extension: that says "try this read again"; this says that the whole run ends, and with which code. Cost of doing nothing: the run could not tell the two apart, and
/// could go on with the next page.
/// </remarks>
internal sealed class IpRunCannotStartException(string code, string message, Exception? inner = null) : Exception($"{code}: {message}", inner)
{
    /// <summary>Why the run ends: a code of <see cref="IpSecureTeam"/> or <see cref="IpFactReadProof"/>.</summary>
    internal string Code { get; } = code;
}
