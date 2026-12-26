// =====================================================================================
//  THROWAWAY SPIKE HARNESS (spaarke-data-onboarding-r1 task 003). NOT product code.
//  Offline self-check of the harness's pure logic (no Dataverse, no token). Run: dotnet run -- selftest
//  Not a product test (ADR-038: measurement harness; results are recorded, not CI).
// =====================================================================================

using System.ServiceModel;
using System.Text.Json;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Onboarding.ThroughputSpike;

internal static class SelfTest
{
    public static int Run()
    {
        var failures = new List<string>();
        void Check(bool ok, string name) { Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {name}"); if (!ok) failures.Add(name); }

        // RFC 4122 style vector: DNS namespace + "www.example.com" -> 2ed6657d-e927-568b-95e1-2665a8aea6a2
        var dns = new Guid("6ba7b810-9dad-11d1-80b4-00c04fd430c8");
        Check(GuidV5.Compute(dns, "www.example.com") == new Guid("2ed6657d-e927-568b-95e1-2665a8aea6a2"), "name-based GUID matches the published version 5 vector");
        Check(GuidV5.For("SPIKE", "a") == GuidV5.For("SPIKE", "a") && GuidV5.For("SPIKE", "a") != GuidV5.For("SPIKE", "b"), "name-based GUID is stable and distinct");

        var rows = Enumerable.Range(0, 20).Select(i => RowFactory.Make("t", i)).ToList();
        Check(rows.Select(r => r.SourceId).Distinct().Count() == 20, "generator ids are unique");
        Check(RowFactory.Make("t", 7).Notes == RowFactory.Make("t", 7).Notes, "generator is deterministic");
        Check(rows[0].ParentSourceId is null && rows[1].ParentSourceId is not null, "every tenth row has no parent");
        Check(rows.All(r => r.Event.Length <= 250 && r.Notes.Length <= 2000 && r.SourceId.Length <= 100), "payload fits the column sizes");

        var withDupes = rows.Concat(rows.Take(3)).ToList();
        var (kept, removed) = RowFactory.Dedupe(withDupes);
        Check(removed == 3 && kept.Count == 20, "duplicate keys within a payload are removed (3 of 23)");

        var upsertAlt = Builders.ToEntity(rows[1], Message.Upsert, KeyMode.Alternate);
        Check(upsertAlt.KeyAttributes.Count == 2 && !upsertAlt.Contains(Names.SourceId) && upsertAlt.Id == Guid.Empty, "upsert by alternate key carries KeyAttributes and no key columns");
        var createGuid = Builders.ToEntity(rows[1], Message.Create, KeyMode.Guid);
        Check(createGuid.Id == rows[1].Id && createGuid.Contains(Names.SourceId), "create with guid keys sets the name-based id and key columns");
        var createAlt = Builders.ToEntity(rows[1], Message.Create, KeyMode.Alternate);
        Check(createAlt.Id == Guid.Empty && createAlt.GetAttributeValue<EntityReference>(Names.Parent).KeyAttributes.Count == 2, "create by alternate key leaves the id to Dataverse and binds the parent by key");
        Check(createGuid.GetAttributeValue<EntityReference>(Names.Parent).Id == rows[1].ParentId, "guid mode binds the parent by id");

        var json = Builders.ToJson(rows[1], Message.Upsert, KeyMode.Alternate);
        Check(json.ContainsKey("@odata.id") && !json.ContainsKey(Names.SourceId) && ((string)json[Names.Parent + "@odata.bind"]!).Contains("sprk_sourceid='PARENT-"), "web api upsert by key uses @odata.id and an alternate-key bind");
        Check(JsonSerializer.Serialize(json).Length > 0, "web api payload serialises");

        Check(WebApiTransport.ErrorCodeFromBody("{\"error\":{\"code\":\"0x80072321\",\"message\":\"x\"}}", out _) == ThrottleCodes.ExecutionTime, "web api error code 0x80072321 maps to the execution-time throttle");
        Check(WebApiTransport.ErrorCodeFromBody("{\"error\":{\"code\":\"0x80072326\",\"message\":\"x\"}}", out _) == ThrottleCodes.Concurrency, "web api error code 0x80072326 maps to the concurrency throttle");
        Check(WebApiTransport.ErrorCodeFromBody("not json", out _) == 0, "unparseable error body maps to 0");

        var fault = new OrganizationServiceFault { ErrorCode = ThrottleCodes.ExecutionTime, Message = "throttled" };
        fault.ErrorDetails["Retry-After"] = TimeSpan.FromSeconds(7);
        var classified = SdkTransport.Classify(new FaultException<OrganizationServiceFault>(fault), 12);
        Check(classified.Throttled is { Code: ThrottleCodes.ExecutionTime } t && t.RetryAfter == TimeSpan.FromSeconds(7) && !t.RetryAfterMissing, "sdk throttle fault yields code and Retry-After");
        var plain = SdkTransport.Classify(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220969, Message = "dup" }), 12);
        Check(plain.Throttled is null && plain.ErrorCode == "-2147220969", "a non-throttle fault is not treated as a throttle");

        var wrapped = new InvalidOperationException("outer", new Exception("Error 0x80072322 Number of requests exceeded the limit") { Data = { ["Retry-After"] = "4" } });
        var viaText = SdkTransport.Classify(wrapped, 3);
        Check(viaText.Throttled is { Code: ThrottleCodes.Requests } w && w.RetryAfter == TimeSpan.FromSeconds(4) && !w.RetryAfterMissing, "a wrapped throttle is recognised from its text and Retry-After in Data");
        Check(SdkTransport.Classify(new Exception("boom"), 1).Throttled is null, "an unrelated exception is not a throttle");

        Check(Stat.Percentile(Enumerable.Range(1, 100).Select(x => (double)x).ToArray(), 95) == 95 && Stat.Percentile(new[] { 5.0 }, 99) == 5, "nearest-rank percentiles");
        Check(ReservedCharacterProbe.PercentEncode("a/b?c+d%e'f") == "a%2Fb%3Fc%2Bd%25e%27f", "percent encoder escapes everything outside the unreserved set");

        Console.WriteLine(failures.Count == 0 ? "selftest: all checks passed" : $"selftest: {failures.Count} FAILED");
        return failures.Count == 0 ? 0 : 1;
    }
}
