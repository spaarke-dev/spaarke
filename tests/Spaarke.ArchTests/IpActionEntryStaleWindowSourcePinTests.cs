using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using Sprk.Bff.Api.Services.Rules.Evaluation.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1, #4386: <see cref="IpActionEntry.ProcessorLockRenewal"/> and <see cref="IpActionEntry.QueueLockDuration"/> (which give the
/// 90-minute stale window of an InProgress run) must equal the values they restate, read from their sources.
/// </summary>
/// <remarks>
/// <para><b>The sources.</b> The renewal is <c>MaxAutoLockRenewalDuration</c> in <c>Services/Jobs/ServiceBusJobProcessor.cs</c> (an inline
/// <c>TimeSpan.FromMinutes(n)</c>). The lock duration is the <c>lockDuration</c> ISO-8601 property of the <c>queues</c> resource of
/// <c>infrastructure/bicep/modules/service-bus.bicep</c>. That resource is one loop over the <c>queueNames</c> parameter, so one value serves every
/// queue; the pin selects <c>sdap-jobs</c> explicitly by requiring that the loop names its queue by the loop variable, that it holds exactly one
/// <c>lockDuration</c> (no per-queue override) and that <c>sdap-jobs</c> is in the parameter's default.</para>
/// <para><b>Controls.</b> <see cref="Pin_MustFireAndMustNotFire"/> feeds altered source text to the same <see cref="Problems"/> helper: a changed
/// renewal, a changed lockDuration, a renewal or lockDuration the parse cannot find, a second lockDuration and a loop without <c>sdap-jobs</c> all
/// report (must fire); the real texts, and a bicep with a comment that mentions another lockDuration, do not (must not fire).
/// Enforced by: this guard (ArchTests in CI and the Stop hook).</para>
/// </remarks>
public class IpActionEntryStaleWindowSourcePinTests
{
    private static readonly string ProcessorPath = Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api", "Services", "Jobs", "ServiceBusJobProcessor.cs");

    private static readonly string BicepPath = Path.Combine(SourceScan.RepoRoot, "infrastructure", "bicep", "modules", "service-bus.bicep");

    private static readonly Regex Renewal = new(
        @"MaxAutoLockRenewalDuration\s*=\s*TimeSpan\.From(?<unit>Hours|Minutes|Seconds)\(\s*(?<n>\d+(?:\.\d+)?)\s*\)",
        RegexOptions.CultureInvariant);

    private static readonly Regex QueuesLoop = new(
        @"resource\s+queues\s+'[^']+'\s*=\s*\[\s*for\s+(?<var>\w+)\s+in\s+(?<list>\w+)\s*:\s*\{",
        RegexOptions.CultureInvariant);

    private static readonly Regex LockDuration = new(@"\blockDuration\s*:\s*'(?<v>[^']*)'", RegexOptions.CultureInvariant);

    private static string StripBicepComments(string bicep) => Regex.Replace(bicep, @"//[^\r\n]*", string.Empty);

    /// <summary>Everything wrong with the two restated constants against the given source texts. Pure.</summary>
    internal static IReadOnlyList<string> Problems(string processorSource, string bicepSource, TimeSpan processorLockRenewal, TimeSpan queueLockDuration)
    {
        var problems = new List<string>();

        var renewals = Renewal.Matches(processorSource);
        if (renewals.Count != 1)
        {
            problems.Add($"ServiceBusJobProcessor.cs must hold exactly one 'MaxAutoLockRenewalDuration = TimeSpan.From...(n)'; found {renewals.Count}. Update IpActionEntry.ProcessorLockRenewal and this pin together.");
        }
        else
        {
            var n = double.Parse(renewals[0].Groups["n"].Value, CultureInfo.InvariantCulture);
            var actual = renewals[0].Groups["unit"].Value switch
            {
                "Hours" => TimeSpan.FromHours(n),
                "Minutes" => TimeSpan.FromMinutes(n),
                _ => TimeSpan.FromSeconds(n),
            };
            if (actual != processorLockRenewal)
                problems.Add($"MaxAutoLockRenewalDuration is {actual} but IpActionEntry.ProcessorLockRenewal is {processorLockRenewal}: the 90-minute stale window no longer matches the redelivery bound.");
        }

        var bicep = StripBicepComments(bicepSource);
        var loop = QueuesLoop.Match(bicep);
        if (!loop.Success)
        {
            problems.Add("service-bus.bicep no longer has a 'resource queues ... = [for x in list: {' loop; find where sdap-jobs gets its lockDuration and update this pin.");
        }
        else
        {
            var depth = 1;
            var i = loop.Index + loop.Length;
            var start = i;
            for (; i < bicep.Length && depth > 0; i++)
                depth += bicep[i] == '{' ? 1 : bicep[i] == '}' ? -1 : 0;
            var block = bicep[start..Math.Max(start, i - 1)];

            if (!Regex.IsMatch(block, @"\bname\s*:\s*" + Regex.Escape(loop.Groups["var"].Value) + @"\s*(\r|\n)"))
                problems.Add("the queues loop does not name each queue by its loop variable, so one lockDuration no longer serves sdap-jobs; update this pin.");

            var list = Regex.Match(bicep, @"\bparam\s+" + Regex.Escape(loop.Groups["list"].Value) + @"\s+array\s*=\s*\[(?<items>[^\]]*)\]");
            if (!list.Success || !Regex.IsMatch(list.Groups["items"].Value, @"'sdap-jobs'"))
                problems.Add("the queues loop's list parameter does not default to a list that holds 'sdap-jobs'.");

            var locks = LockDuration.Matches(block);
            if (locks.Count != 1)
            {
                problems.Add($"the queues resource must hold exactly one lockDuration (one value for every queue, sdap-jobs included); found {locks.Count}.");
            }
            else
            {
                TimeSpan actual;
                try
                {
                    actual = XmlConvert.ToTimeSpan(locks[0].Groups["v"].Value);
                }
                catch (FormatException)
                {
                    problems.Add($"lockDuration '{locks[0].Groups["v"].Value}' is not an ISO-8601 duration this pin can read.");
                    return problems;
                }

                if (actual != queueLockDuration)
                    problems.Add($"the sdap-jobs lockDuration is {actual} but IpActionEntry.QueueLockDuration is {queueLockDuration}: the 90-minute stale window no longer matches the redelivery bound.");
            }
        }

        return problems;
    }

    [Fact(DisplayName = "#4386: IpActionEntry.ProcessorLockRenewal equals ServiceBusJobProcessor's MaxAutoLockRenewalDuration and QueueLockDuration equals the sdap-jobs lockDuration in service-bus.bicep")]
    public void RestatedConstants_EqualTheirSources()
    {
        var problems = Problems(SourceScan.ReadText(ProcessorPath), File.ReadAllText(BicepPath), IpActionEntry.ProcessorLockRenewal, IpActionEntry.QueueLockDuration);

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact(DisplayName = "#4386 pin controls: a changed renewal, a changed lockDuration, a missing or second value and a loop without sdap-jobs report; the real sources and a commented lockDuration do not")]
    public void Pin_MustFireAndMustNotFire()
    {
        var processor = SourceScan.ReadText(ProcessorPath);
        var bicep = File.ReadAllText(BicepPath);
        var renewal = IpActionEntry.ProcessorLockRenewal;
        var queueLock = IpActionEntry.QueueLockDuration;

        // Guard the fixtures themselves: each substitution below must change the text, or the control proves nothing.
        static string Replace(string text, string from, string to) =>
            text.Contains(from, StringComparison.Ordinal) ? text.Replace(from, to, StringComparison.Ordinal) : throw new InvalidOperationException($"'{from}' is not in the source; update this control.");

        // MUST NOT FIRE: the real sources, and a comment that mentions another lockDuration.
        Assert.Empty(Problems(processor, bicep, renewal, queueLock));
        Assert.Empty(Problems(processor, "// lockDuration: 'PT9M'\n" + bicep, renewal, queueLock));

        // MUST FIRE.
        Assert.Single(Problems(Replace(processor, "TimeSpan.FromMinutes(10)", "TimeSpan.FromMinutes(15)"), bicep, renewal, queueLock));
        Assert.Single(Problems(Replace(processor, "MaxAutoLockRenewalDuration", "MaxAutoLockRenewalDurationX"), bicep, renewal, queueLock));
        Assert.Single(Problems(processor, Replace(bicep, "lockDuration: 'PT5M'", "lockDuration: 'PT10M'"), renewal, queueLock));
        Assert.Single(Problems(processor, Replace(bicep, "lockDuration: 'PT5M'", "lockDuration: 'five minutes'"), renewal, queueLock));
        Assert.Single(Problems(processor, Replace(bicep, "lockDuration: 'PT5M'", "lockDuration: 'PT5M'\n    lockDuration: 'PT5M'"), renewal, queueLock));
        Assert.Single(Problems(processor, Replace(bicep, "['sdap-jobs', 'document-indexing']", "['document-indexing']"), renewal, queueLock));
        Assert.Single(Problems(processor, Replace(bicep, "name: queueName", "name: 'document-indexing'"), renewal, queueLock));
    }
}
