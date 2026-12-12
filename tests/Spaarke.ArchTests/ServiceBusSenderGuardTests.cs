using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Structural fitness function: the BFF opens a Service Bus sender (an AMQP link, about 300 ms on dev) in ONE place,
/// <c>ServiceBusSenderCache</c>, so a send reuses a link instead of building and abandoning one per send.
/// </summary>
/// <remarks>
/// <para><b>Why a guard.</b> Before the cache existed seven sites each called <c>CreateSender</c> themselves, one of them
/// (<c>JobSubmissionService</c>) without ever disposing the sender. A new send site copies the nearest example, so without a guard the
/// per-send sender comes back by the same route it left.</para>
/// <para><b>Scope.</b> <c>src/server/api/Sprk.Bff.Api/**</c>. The L2 control plane is a separate deployable with its own long-lived
/// sender and no reference to the BFF (see <see cref="ServiceBusClientGuardTests"/>). There is no allowlist: the cache file is the one
/// place the rule points to. Receivers and processors are unaffected (<c>CreateReceiver</c>, <c>CreateProcessor</c>).</para>
/// <para>MAINTAIN-class (ADR-038 A1): the mechanism, not scaffolding. The rule is not yet written into
/// <c>.claude/constraints/jobs.md</c> (sub-agents cannot edit <c>.claude/</c>); this test is where it lives.</para>
/// </remarks>
public class ServiceBusSenderGuardTests
{
    private const string CacheRelativePath =
        "src/server/api/Sprk.Bff.Api/Infrastructure/Auth/ServiceBusSenderCache.cs";

    private const string BffRelativeRoot = "src/server/api/Sprk.Bff.Api/";

    [Fact]
    public void CreateSender_IsCalledOnlyInTheSenderCache()
    {
        var offenders = new List<string>();

        foreach (var file in SourceScan.ServerSourceFiles())
        {
            var relative = SourceScan.Relative(file).Replace('\\', '/');
            if (!relative.Contains(BffRelativeRoot, StringComparison.OrdinalIgnoreCase) ||
                relative.EndsWith(CacheRelativePath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var (line, text) in FindDirectSenderCreations(SourceScan.ReadLines(file)))
            {
                offenders.Add($"{relative}:{line}: {text}");
            }
        }

        Assert.True(
            offenders.Count == 0,
            "A Service Bus sender must come from ServiceBusSenderCache.Get(entityName), not from ServiceBusClient.CreateSender: each " +
            "CreateSender opens a new AMQP link (about 300 ms on dev), and a sender nobody disposes leaks it. Inject " +
            "ServiceBusSenderCache and call Get; the cache owns the sender's lifetime, so do not dispose it. Found: " +
            string.Join(" | ", offenders));
    }

    [Fact]
    public void Detector_FiresOnADirectCreateSender_AndIgnoresTheSanctionedShapes()
    {
        // Must fire: the per-send shapes the cache replaced.
        var violations = FindDirectSenderCreations(new[]
        {
            "var sender = _serviceBusClient.CreateSender(queueName);",
            "await using var sender = client.CreateSender(queue);",
            "_sender = serviceBusClient.CreateSender(options.QueueName);",
        }).ToList();
        Assert.Equal(new[] { 1, 2, 3 }, violations.Select(v => v.Line).ToArray());

        // Must not fire: the sanctioned call, a comment that names the method, and other entities.
        var clean = FindDirectSenderCreations(new[]
        {
            "var sender = _senderCache.Get(queueName);",
            "// the old shape was client.CreateSender(queue)",
            "var receiver = _client.CreateReceiver(queue);",
            "var processor = _client.CreateProcessor(queue, options);",
        }).ToList();
        Assert.Empty(clean);
    }

    private static IEnumerable<(int Line, string Text)> FindDirectSenderCreations(IReadOnlyList<string> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var code = SourceScan.StripLineComment(lines[i]);
            if (code.Contains(".CreateSender(", StringComparison.Ordinal))
            {
                yield return (i + 1, code.Trim());
            }
        }
    }
}
