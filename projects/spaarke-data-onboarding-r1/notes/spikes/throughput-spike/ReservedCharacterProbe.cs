// =====================================================================================
//  THROWAWAY SPIKE HARNESS (spaarke-data-onboarding-r1 task 003). NOT product code.
//  Reserved-character probe for alternate-key values (spec FR-13, research Open question 4).
//  For each of / < > * % & : \ ? + (and one control id with none of them) it tries three channels:
//    (a) SDK UpsertMultiple with KeyAttributes
//    (b) Web API UpsertMultiple with @odata.id carrying the key
//    (c) Web API GET by alternate key
//  Web API channels run in two variants: percent-encoded (what a careful caller sends) and raw.
//  Outcomes: succeeded (the pre-created row was addressed), failed (error response), wrong-row
//  (the call succeeded but another row, or a new row, was touched).
//  Not part of Spaarke.sln, src/ or tests/. Removed at project wrap-up (task 090).
// =====================================================================================

using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;

namespace Spaarke.Onboarding.ThroughputSpike;

internal static class ReservedCharacterProbe
{
    private static readonly (string Label, char Value)[] Listed =
    {
        ("slash", '/'), ("lt", '<'), ("gt", '>'), ("star", '*'), ("percent", '%'),
        ("ampersand", '&'), ("colon", ':'), ("backslash", '\\'), ("question", '?'), ("plus", '+'),
    };

    // Not on the FR-13 list. If one of these breaks key access the rule must be widened, which only the owner may do.
    private static readonly (string Label, char Value)[] Extended =
    {
        ("apostrophe", '\''), ("hash", '#'), ("at", '@'), ("comma", ','), ("semicolon", ';'), ("equals", '='),
        ("lparen", '('), ("rparen", ')'), ("space", ' '), ("dquote", '"'), ("dollar", '$'), ("bang", '!'),
        ("pipe", '|'), ("caret", '^'), ("lbrace", '{'), ("rbrace", '}'), ("tilde", '~'), ("lbracket", '['),
        ("rbracket", ']'), ("dot", '.'), ("hyphen", '-'), ("underscore", '_'), ("eacute", 'é'),
    };

    private sealed record Cell(string Channel, string Variant, string Outcome, string Detail);

    public static async Task<int> RunAsync(SpikeContext ctx, Args args)
    {
        var extended = args.Has("extended");
        var probes = new List<(string Group, string Label, string Value)> { ("control", "control", "") };
        probes.AddRange(Listed.Select(p => ("listed", p.Label, p.Value.ToString())));
        if (extended) probes.AddRange(Extended.Select(p => ("extended", p.Label, p.Value.ToString())));
        ctx.Budget.Reserve(probes.Count, "reserved-character probe rows");

        var run = args.Get("run", DateTime.UtcNow.ToString("HHmmss", CultureInfo.InvariantCulture));
        using var csv = new CsvOut(ctx, "reserved-chars", "group", "label", "code_point", "channel", "variant", "outcome", "sent_as_intended", "detail");
        var escalate = new List<string>();
        var index = 0;
        foreach (var (group, label, value) in probes)
        {
            index++;
            var id = group == "control" ? $"PCTRL{run}" : $"P{run}{index:D2}{value}Q";
            var codePoint = value.Length == 0 ? "none" : "U+" + char.ConvertToUtf32(value, 0).ToString("X4", CultureInfo.InvariantCulture);

            Guid rowId;
            try { rowId = await ctx.Service.CreateAsync(new Entity(Names.Table) { [Names.SourceSystem] = Names.ProbeSystem, [Names.SourceId] = id, ["sprk_name"] = $"probe {label}" }); }
            catch (Exception ex)
            {
                csv.Row(group, label, codePoint, "precreate", "plain create", "failed", true, SdkTransport.Short(ex.Message));
                if (group != "extended") escalate.Add($"{label}: could not create the probe row ({SdkTransport.Short(ex.Message)})");
                continue;
            }

            var cells = new List<Cell> { await ChannelSdkAsync(ctx, id, rowId, $"a-{run}-{index}") };
            cells.AddRange(await ChannelWebApiUpsertAsync(ctx, id, rowId, $"b-{run}-{index}"));
            cells.AddRange(await ChannelWebApiGetAsync(ctx, id, rowId));
            foreach (var c in cells) csv.Row(group, label, codePoint, c.Channel, c.Variant, c.Outcome, c.Detail.StartsWith("wire-ok", StringComparison.Ordinal) || !c.Detail.StartsWith("wire-changed", StringComparison.Ordinal), c.Detail);

            // Escalation checks (POML trigger 2). The encoded variant decides whether a channel "works".
            var verdicts = new[]
            {
                cells.First(c => c.Channel == "sdk-keyattributes").Outcome,
                cells.First(c => c.Channel == "webapi-odata-id" && c.Variant == "encoded").Outcome,
                cells.First(c => c.Channel == "webapi-get-by-key" && c.Variant == "encoded").Outcome,
            };
            var allOk = verdicts.All(v => v == "succeeded");
            Console.WriteLine($"  {label,-11} {codePoint,-7} sdk={verdicts[0]}, odata.id={verdicts[1]}, get={verdicts[2]}");
            if (group == "listed" && allOk) escalate.Add($"{label} ({codePoint}) works in every channel");
            if (group == "extended" && !allOk) escalate.Add($"{label} ({codePoint}) is outside the FR-13 list but breaks key access ({string.Join('/', verdicts)})");
            if (group == "control" && !allOk) escalate.Add($"the control id failed ({string.Join('/', verdicts)}): the probe itself is not trustworthy");
        }

        Console.WriteLine($"Wrote {csv.Path}");
        if (escalate.Count > 0)
        {
            Console.WriteLine("ESCALATE (POML trigger 2): stop and report to the owner; the FR-13 rule is a spec contract.");
            foreach (var e in escalate) Console.WriteLine("  - " + e);
            return 4;
        }
        return 0;
    }

    private static async Task<Cell> ChannelSdkAsync(SpikeContext ctx, string id, Guid rowId, string marker)
    {
        try
        {
            var target = new Entity(Names.Table, Builders.KeyOf(Names.ProbeSystem, id)) { ["sprk_event"] = marker };
            var response = (UpsertMultipleResponse)await ctx.Service.ExecuteAsync(new UpsertMultipleRequest { Targets = new EntityCollection(new List<Entity> { target }) { EntityName = Names.Table } });
            var result = response.Results[0];
            var touched = await RowsWithEventAsync(ctx, marker);
            var outcome = touched.Count == 1 && touched[0] == rowId && !result.RecordCreated ? "succeeded" : "wrong-row";
            return new Cell("sdk-keyattributes", "keyattributes", outcome, $"recordCreated={result.RecordCreated}; rows with marker={touched.Count}");
        }
        catch (Exception ex) { return new Cell("sdk-keyattributes", "keyattributes", "failed", SdkTransport.Short(ex.Message)); }
    }

    private static async Task<List<Cell>> ChannelWebApiUpsertAsync(SpikeContext ctx, string id, Guid rowId, string markerBase)
    {
        var cells = new List<Cell>();
        foreach (var encoded in new[] { true, false })
        {
            var variant = encoded ? "encoded" : "raw";
            var marker = $"{markerBase}-{variant}";
            try
            {
                var body = JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["Targets"] = new[]
                    {
                        new Dictionary<string, object?>
                        {
                            ["@odata.type"] = "Microsoft.Dynamics.CRM." + Names.Table,
                            ["@odata.id"] = Literal(id, encoded, withEntitySet: true),
                            ["sprk_event"] = marker,
                        },
                    },
                });
                using var resp = await ctx.SendWebApiAsync(HttpMethod.Post, $"{Names.EntitySet}/Microsoft.Dynamics.CRM.UpsertMultiple", body);
                var text = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode)
                {
                    WebApiTransport.ErrorCodeFromBody(text, out var message);
                    cells.Add(new Cell("webapi-odata-id", variant, "failed", $"HTTP {(int)resp.StatusCode} {SdkTransport.Short(message)}"));
                    continue;
                }
                var touched = await RowsWithEventAsync(ctx, marker);
                cells.Add(new Cell("webapi-odata-id", variant, touched.Count == 1 && touched[0] == rowId ? "succeeded" : "wrong-row", $"HTTP {(int)resp.StatusCode}; rows with marker={touched.Count}"));
            }
            catch (Exception ex) { cells.Add(new Cell("webapi-odata-id", variant, "failed", SdkTransport.Short(ex.Message))); }
        }
        return cells;
    }

    private static async Task<List<Cell>> ChannelWebApiGetAsync(SpikeContext ctx, string id, Guid rowId)
    {
        var cells = new List<Cell>();
        foreach (var encoded in new[] { true, false })
        {
            var variant = encoded ? "encoded" : "raw";
            try
            {
                var url = ctx.WebApiBase + Literal(id, encoded, withEntitySet: true) + $"?$select={Names.IdAttribute}";
                var uri = new Uri(url, UriKind.Absolute);
                var asIntended = uri.AbsoluteUri.Equals(url, StringComparison.Ordinal);
                using var resp = await ctx.SendWebApiAsync(HttpMethod.Get, url);
                var text = await resp.Content.ReadAsStringAsync();
                var prefix = asIntended ? "wire-ok; " : "wire-changed; ";
                if (!resp.IsSuccessStatusCode) { cells.Add(new Cell("webapi-get-by-key", variant, "failed", $"{prefix}HTTP {(int)resp.StatusCode}")); continue; }
                using var doc = JsonDocument.Parse(text);
                var got = doc.RootElement.TryGetProperty(Names.IdAttribute, out var p) ? p.GetGuid() : Guid.Empty;
                cells.Add(new Cell("webapi-get-by-key", variant, got == rowId ? "succeeded" : "wrong-row", $"{prefix}HTTP {(int)resp.StatusCode}"));
            }
            catch (Exception ex) { cells.Add(new Cell("webapi-get-by-key", variant, "failed", "wire-changed; " + SdkTransport.Short(ex.Message))); }
        }
        return cells;
    }

    private static async Task<List<Guid>> RowsWithEventAsync(SpikeContext ctx, string marker)
    {
        var query = new QueryExpression(Names.Table) { ColumnSet = new ColumnSet(false) };
        query.Criteria.AddCondition("sprk_event", ConditionOperator.Equal, marker);
        return (await ctx.Service.RetrieveMultipleAsync(query)).Entities.Select(e => e.Id).ToList();
    }

    /// <summary>Alternate-key address, e.g. sprk_onboardingspikes(sprk_sourcesystem='PROBE',sprk_sourceid='P01%2FQ'). Encoded percent-encodes every byte outside the unreserved set.</summary>
    private static string Literal(string id, bool encoded, bool withEntitySet)
    {
        string Lit(string v) => (encoded ? PercentEncode(v.Replace("'", "''")) : v.Replace("'", "''"));
        var key = $"{Names.SourceSystem}='{Lit(Names.ProbeSystem)}',{Names.SourceId}='{Lit(id)}'";
        return withEntitySet ? $"{Names.EntitySet}({key})" : key;
    }

    internal static string PercentEncode(string value)
    {
        var sb = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if (b < 128 && (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~')) sb.Append(c);
            else sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }
}
