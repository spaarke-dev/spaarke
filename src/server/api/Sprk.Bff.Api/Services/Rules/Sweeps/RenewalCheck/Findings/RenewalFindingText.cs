using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NodaTime;
using NodaTime.Text;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.Findings;

/// <summary>
/// spaarke-rules-engine-r1 task 405m: the fixed text of the Task that shows a right's findings. A line names a period, which of its Tasks and the date that Task shows, and
/// nothing else but, for a Task whose seal is not verified, one fixed sentence about the Task itself. No kind of finding, no name and no reference.
/// </summary>
internal static class RenewalFindingText
{
    internal const string Title = "Check the renewals of this IP right";

    internal const string Body = "The daily renewal check found something to look at in the renewal tasks below.";

    internal const string Payment = "Check the renewal record before you pay, or ask someone who can open it.";

    internal const string General = "The renewals of this right need checking. " + Payment;

    internal const string Last = "This task closes by itself when nothing is left to check. If you can't see what needs to be corrected, ask your administrator.";

    internal const string Administrator = "Ask your administrator.";

    /// <summary>The longest text <c>sprk_event.sprk_description</c> takes.</summary>
    internal const int MaxLength = 2000;

    private const string Break = "\n\n";

    private static readonly LocalDatePattern Date = LocalDatePattern.Create("d MMMM uuuu", CultureInfo.InvariantCulture);

    /// <summary>The text for these lines, in their order. Lines that do not fit are stood for by <see cref="General"/>.</summary>
    internal static string Of(IReadOnlyList<RenewalFindingLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var all = lines.Select(Line).ToList();
        if (Whole(all) is { Length: <= MaxLength } text)
            return text;

        var fitting = all.Count;
        while (fitting > 0 && Whole([.. all.Take(fitting), General]).Length > MaxLength)
            fitting--;
        return Whole([.. all.Take(fitting).Where(l => l != General), General]);
    }

    /// <summary>The hash a text is compared by.</summary>
    internal static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];

    private static string Whole(IReadOnlyList<string> lines) => Body + Break + string.Join('\n', lines) + Break + Last;

    private static string Line(RenewalFindingLine line)
    {
        if (line.Period is not { } period)
            return General;
        var text = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"Renewal period {period}, {TaskOf(line.Member)} task"));
        if (line.ShownDate is { } date)
            text.Append(", due ").Append(Date.Format(date));
        text.Append(". ");
        if (SealOf(line.SealCode) is { } seal)
            text.Append(seal).Append(' ').Append(Administrator).Append(' ');
        return text.Append(Payment).ToString();
    }

    private static string TaskOf(string? member) => member switch
    {
        RenewalMembers.Grace => "grace period",
        RenewalMembers.Instruction => "instruction",
        _ => "payment",
    };

    private static string? SealOf(string? code) => code switch
    {
        RenewalCheckCodes.TaskChangedOutside => "This task was changed outside the system.",
        RenewalCheckCodes.TaskMadeBeforeSeal =>
            "This task was made before the system began sealing its tasks, so it can't be checked. The rules engine leaves it alone.",
        RenewalCheckCodes.TaskHasNoSeal => "This task has no seal. The rules engine leaves it alone until this is looked into.",
        _ => null,
    };
}
