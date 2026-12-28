using NodaTime;
using Spaarke.Rules.Model;
using Xunit;

namespace Spaarke.Rules.Tests.Model;

/// <summary>
/// Task 102 (spec FR-01, design 6.1): a parameter set loads from the task-001 examples with typed values; the value for an office on
/// a date resolves (a specific office beats ANY); windows for one office do not overlap; and every value has its declared type.
/// </summary>
public class ParametersLoaderTests
{
    private const string Treaty = "parameters.valid.treaty-periods.json";

    private const string Typed = """
        {
          "schemaVersion": "1.0",
          "parameterSetId": "FEES-TEST",
          "assurance": "migrated-draft",
          "migratedFrom": [101, 102],
          "sources": [],
          "parameters": [
            { "code": "US.FEE.MAINT_1", "valueType": "integer", "values": [
              { "office": "US", "effectiveFrom": "2025-01-19", "effectiveTo": "2026-12-29", "value": 2150, "provisional": true },
              { "office": "US", "effectiveFrom": "2026-12-30", "value": 2250 } ] },
            { "code": "US.REGIME.START", "valueType": "date", "values": [
              { "office": "ANY", "effectiveFrom": "2000-01-01", "value": "2013-03-19" } ] },
            { "code": "US.SMALL_ENTITY.ALLOWED", "valueType": "boolean", "values": [
              { "office": "US", "effectiveFrom": "2000-01-01", "value": true } ] },
            { "code": "EP.RENEWAL.BASIS", "valueType": "code", "values": [
              { "office": "EP", "effectiveFrom": "2000-01-01", "value": "FILING_DATE" } ] }
          ]
        }
        """;

    [Fact(DisplayName = "FR-01: the valid parameter example loads with typed period values and two reminder sets")]
    public void ValidParametersLoad()
    {
        var result = ParametersLoader.Load(CatalogExampleFiles.Read(Treaty), Treaty);

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        Assert.Empty(result.Diagnostics);
        var set = result.Value!;
        Assert.Equal("TREATY-PERIODS", set.ParameterSetId);
        Assert.Equal(3, set.Sources.Count);
        Assert.Equal(2, set.Parameters.Count);

        var hague = set.FindParameter("HAGUE.REFUSAL_PERIOD")!;
        Assert.Equal(ParametersValueType.Period, hague.ValueType);
        Assert.Equal(2, hague.Values.Count);
        Assert.Equal("US", hague.Values[1].Office);
        Assert.Equal(new LocalDate(2015, 5, 13), hague.Values[1].Effective.From);
        Assert.Equal(new ParametersPeriod(1, 0, 0), Assert.IsType<ParametersPeriodValue>(hague.Values[1].Value).Value);
        Assert.Equal("HAGUE-GENEVA-ACT", hague.Values[1].SourceAuthority);

        var standard = set.FindReminderSet("STD-PATENT-RESPONSE")!;
        Assert.Equal(3, standard.Reminders.Count);
        Assert.Equal(new ParametersPeriod(0, 1, 0), standard.Reminders[0].Before);
        Assert.Equal(new ParametersPeriod(0, 0, 14), standard.Reminders[1].Before);
        Assert.Equal(ParametersDelivery.Email, standard.Reminders[1].Delivery);
        Assert.Equal("DOCKETING_TEAM", standard.Reminders[2].RecipientRole);
        Assert.Equal(ParametersDelivery.Digest, set.FindReminderSet("STD-ANNUITY")!.Reminders[0].Delivery);
        Assert.Null(set.FindParameter("hague.refusal_period"));
    }

    [Fact(DisplayName = "FR-01: every valid parameter example loads; every invalid one does not")]
    public void ValidExamplesLoadAndInvalidOnesDoNot()
    {
        var valid = CatalogExampleFiles.Names("parameters", "valid");
        var invalid = CatalogExampleFiles.Names("parameters", "invalid");

        Assert.NotEmpty(valid);
        Assert.Equal(2, invalid.Count);
        foreach (var name in valid)
        {
            Assert.True(ParametersLoader.Load(CatalogExampleFiles.Read(name), name).Succeeded, name);
        }

        foreach (var name in invalid)
        {
            var result = ParametersLoader.Load(CatalogExampleFiles.Read(name), name);
            Assert.Null(result.Value);
            Assert.NotEmpty(result.Errors);
        }
    }

    [Theory(DisplayName = "FR-01: each invalid parameter example is rejected for its stated reason, at the stated place")]
    [InlineData("parameters.invalid.label-period.json", "PATTERN", "/parameters/0/values/0/value")]
    [InlineData("parameters.invalid.missing-sources.json", "REQUIRED-PROPERTY", "/sources")]
    public void InvalidExampleIsRejectedForItsReason(string file, string id, string pointer)
    {
        var error = Assert.Single(ParametersLoader.Load(CatalogExampleFiles.Read(file), file).Errors);

        Assert.Equal(id, error.Id);
        Assert.Equal(pointer, error.Pointer);
    }

    [Theory(DisplayName = "Owner decision 2026-12-13: a reminder recipient that is not a task assignee role code or a closed notice team code is refused (an old label, an unknown team, a party role, another case)")]
    [InlineData("RESPONSIBLE_ATTORNEY")]
    [InlineData("CLIENT_CONTACT")]
    [InlineData("LEGAL_TEAM")]
    [InlineData("annuity_team")]
    [InlineData("APPLICANT")]
    [InlineData("assignedattorney1")]
    public void ReminderRecipientThatIsNotARoleCodeIsRefused(string role)
    {
        var json = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(Treaty), root => root["reminderSets"]![0]!["reminders"]![1]!["recipientRole"] = role);

        var result = ParametersLoader.Load(json, Treaty);

        Assert.Null(result.Value);
        var error = Assert.Single(result.Errors);
        Assert.Equal("UNKNOWN-VALUE", error.Id);
        Assert.Equal("/reminderSets/0/reminders/1/recipientRole", error.Pointer);
        Assert.Contains("assignedAttorney1", error.Message);
        Assert.Contains("ANNUITY_TEAM", error.Message);
    }

    [Theory(DisplayName = "Task 407c: each closed notice team role code is a valid reminder recipient (the settings map it to a notice group)")]
    [InlineData("ANNUITY_TEAM")]
    [InlineData("DOCKETING_TEAM")]
    public void ReminderRecipientThatIsANoticeTeamCodeLoads(string role)
    {
        var json = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(Treaty), root => root["reminderSets"]![0]!["reminders"]![1]!["recipientRole"] = role);

        var result = ParametersLoader.Load(json, Treaty);

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        Assert.Equal(role, result.Value!.FindReminderSet("STD-PATENT-RESPONSE")!.Reminders[1].RecipientRole);
    }

    [Theory(DisplayName = "Owner decision 2026-12-13: each of the six task assignee role codes is a valid reminder recipient")]
    [InlineData("assignedAttorney1")]
    [InlineData("assignedAttorney2")]
    [InlineData("assignedParalegal1")]
    [InlineData("assignedParalegal2")]
    [InlineData("assignedToInternal")]
    [InlineData("assignedToExternal")]
    public void ReminderRecipientThatIsARoleCodeLoads(string role)
    {
        var json = CatalogExampleFiles.Edit(CatalogExampleFiles.Read(Treaty), root => root["reminderSets"]![0]!["reminders"]![1]!["recipientRole"] = role);

        var result = ParametersLoader.Load(json, Treaty);

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        Assert.Equal(role, result.Value!.FindReminderSet("STD-PATENT-RESPONSE")!.Reminders[1].RecipientRole);
    }

    [Fact(DisplayName = "Design 6.1: the specific office wins over ANY, and the value in force on the date is the one resolved")]
    public void ResolutionPrefersTheSpecificOfficeAndTheDate()
    {
        var set = ParametersLoader.Load(CatalogExampleFiles.Read(Treaty)).Value!;
        var hague = set.FindParameter("HAGUE.REFUSAL_PERIOD")!;
        var pct = set.FindParameter("PCT.NATIONAL_PHASE_PERIOD")!;

        Assert.Equal("P1Y", Period(hague.Resolve("US", new LocalDate(2020, 1, 1))));
        Assert.Equal("P6M", Period(hague.Resolve("JP", new LocalDate(2020, 1, 1))));
        Assert.Equal("P6M", Period(hague.Resolve("US", new LocalDate(2010, 1, 1))));
        Assert.Equal("P6M", Period(hague.Resolve("ANY", new LocalDate(2020, 1, 1))));
        Assert.Equal("P2Y7M", Period(pct.Resolve("EP", new LocalDate(2008, 1, 1))));
        Assert.Equal("P2Y6M", Period(pct.Resolve("EP", new LocalDate(2007, 12, 12))));
        Assert.Null(pct.Resolve("EP", new LocalDate(2001, 1, 1)));
        Assert.Null(pct.Resolve("US", new LocalDate(1999, 1, 1)));

        static string Period(ParametersValue? value) => Assert.IsType<ParametersPeriodValue>(value!.Value).Value.Text;
    }

    [Fact(DisplayName = "FR-01: integer, date, boolean and code values load typed; a migrated draft may have no sources")]
    public void TypedValuesLoad()
    {
        var result = ParametersLoader.Load(Typed, "fees.json");

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        var set = result.Value!;
        Assert.Equal([101, 102], set.MigratedFrom);
        var fee = set.FindParameter("US.FEE.MAINT_1")!;
        Assert.Equal(2150L, Assert.IsType<ParametersIntegerValue>(fee.Values[0].Value).Value);
        Assert.True(fee.Values[0].Provisional);
        Assert.False(fee.Values[1].Provisional);
        Assert.Equal(2250L, Assert.IsType<ParametersIntegerValue>(fee.Resolve("US", new LocalDate(2027, 1, 1))!.Value).Value);
        Assert.Equal(new LocalDate(2013, 3, 19), Assert.IsType<ParametersDateValue>(set.FindParameter("US.REGIME.START")!.Values[0].Value).Value);
        Assert.True(Assert.IsType<ParametersBooleanValue>(set.FindParameter("US.SMALL_ENTITY.ALLOWED")!.Values[0].Value).Value);
        Assert.Equal("FILING_DATE", Assert.IsType<ParametersCodeValue>(set.FindParameter("EP.RENEWAL.BASIS")!.Values[0].Value).Value);
        Assert.All(set.Parameters.SelectMany(p => p.Values), v => Assert.Equal(v.Value.ValueType, set.Parameters.First(p => p.Values.Contains(v)).ValueType));
    }

    [Fact(DisplayName = "Negative: overlapping windows for one office are a load error; adjacent windows and different offices are fine")]
    public void OverlappingWindowsAreAnError()
    {
        // Typed has US 2025-01-19..2026-12-29 and 2026-12-30..open: adjacent, so it loads (TypedValuesLoad).
        var overlap = CatalogExampleFiles.Edit(
            Typed,
            root => root["parameters"]![0]!["values"]![0]!["effectiveTo"] = "2026-12-30");
        var otherOffice = CatalogExampleFiles.Edit(
            Typed,
            root => root["parameters"]![0]!["values"]![0]!["office"] = "EP");
        var openEnded = CatalogExampleFiles.Edit(
            Typed,
            root => root["parameters"]![0]!["values"]![0]!.AsObject().Remove("effectiveTo"));

        var error = Assert.Single(ParametersLoader.Load(overlap, "fees.json").Errors);

        Assert.Equal("PARAMS-WINDOW-OVERLAP", error.Id);
        Assert.Equal("US.FEE.MAINT_1", error.Code);
        Assert.Equal("fees.json#/parameters/0/values/1/effectiveFrom", error.Location);
        Assert.True(ParametersLoader.Load(otherOffice).Succeeded);
        Assert.Equal("PARAMS-WINDOW-OVERLAP", Assert.Single(ParametersLoader.Load(openEnded).Errors).Id);
    }

    [Fact(DisplayName = "Negative: a value of the wrong type, a bad day, an unknown source and an inverted window are each reported at the value")]
    public void ValueErrors()
    {
        var wrongType = CatalogExampleFiles.Edit(Typed, root => root["parameters"]![0]!["values"]![0]!["value"] = "2150");
        var badDay = CatalogExampleFiles.Edit(Typed, root => root["parameters"]![1]!["values"]![0]!["value"] = "2027-02-30");
        var badSource = CatalogExampleFiles.Edit(Typed, root => root["parameters"]![0]!["values"]![0]!["source"] = "NOPE");
        var inverted = CatalogExampleFiles.Edit(Typed, root => root["parameters"]![0]!["values"]![0]!["effectiveTo"] = "2024-12-31");
        var provisionalFalse = CatalogExampleFiles.Edit(Typed, root => root["parameters"]![0]!["values"]![0]!["provisional"] = false);
        var phrase = CatalogExampleFiles.Edit(Typed, root => root["parameters"]![3]!["values"]![0]!["value"] = "filing date");

        Assert.Contains(ParametersLoader.Load(wrongType).Errors, e => e.Id == "TYPE-MISMATCH" && e.Pointer == "/parameters/0/values/0/value");
        Assert.Contains(ParametersLoader.Load(badDay).Errors, e => e.Id == "INVALID-DATE" && e.Pointer == "/parameters/1/values/0/value");
        Assert.Contains(ParametersLoader.Load(badSource).Errors, e => e.Id == "PARAMS-UNKNOWN-SOURCE" && e.Pointer == "/parameters/0/values/0/source");
        Assert.Contains(ParametersLoader.Load(inverted).Errors, e => e.Id == "WINDOW-INVERTED" && e.Pointer == "/parameters/0/values/0/effectiveTo");
        Assert.Contains(ParametersLoader.Load(provisionalFalse).Errors, e => e.Id == "CONST" && e.Pointer == "/parameters/0/values/0/provisional");
        Assert.Contains(ParametersLoader.Load(phrase).Errors, e => e.Id == "PATTERN" && e.Pointer == "/parameters/3/values/0/value");
    }

    [Fact(DisplayName = "FR-06: assurance rules and duplicate codes in a parameter set")]
    public void AssuranceAndDuplicateRules()
    {
        var migratedWithoutIds = CatalogExampleFiles.Edit(Typed, root => root.Remove("migratedFrom"));
        var heliosWithoutRefs = CatalogExampleFiles.Edit(Typed, root => root["assurance"] = "helios-draft");
        var authoredWithoutSources = CatalogExampleFiles.Edit(Typed, root => root["assurance"] = "authored-draft");
        var duplicateParameter = CatalogExampleFiles.Edit(Typed, root => root["parameters"]![1]!["code"] = "US.FEE.MAINT_1");
        var noContent = CatalogExampleFiles.Edit(Typed, root => root.Remove("parameters"));
        var duplicateReminderSet = CatalogExampleFiles.Edit(
            CatalogExampleFiles.Read(Treaty),
            root => root["reminderSets"]![1]!["code"] = "STD-PATENT-RESPONSE");

        Assert.Contains(ParametersLoader.Load(migratedWithoutIds).Errors, e => e.Id == "REQUIRED-PROPERTY" && e.Pointer == "/migratedFrom");
        Assert.Contains(ParametersLoader.Load(heliosWithoutRefs).Errors, e => e.Id == "REQUIRED-PROPERTY" && e.Pointer == "/heliosFrom");
        Assert.Contains(ParametersLoader.Load(authoredWithoutSources).Errors, e => e.Id == "PARAMS-SOURCES-REQUIRED" && e.Pointer == "/sources");
        var duplicate = Assert.Single(ParametersLoader.Load(duplicateParameter).Errors);
        Assert.Equal("PARAMS-DUPLICATE-CODE", duplicate.Id);
        Assert.Equal("US.FEE.MAINT_1", duplicate.Code);
        Assert.Equal("/parameters/1/code", duplicate.Pointer);
        Assert.Equal("PARAMS-EMPTY", Assert.Single(ParametersLoader.Load(noContent).Errors).Id);
        Assert.Equal("/reminderSets/1/code", Assert.Single(ParametersLoader.Load(duplicateReminderSet).Errors).Pointer);
    }

    [Fact(DisplayName = "NFR-01: a record that holds a date prints it as ISO text, whatever the thread culture")]
    public void DateRecordsPrintIsoText()
    {
        var effective = new ContentEffective(new LocalDate(2026, 2, 28), null);
        var date = new ParametersDateValue(new LocalDate(2027, 12, 31));
        var range = new ParametersCycleDateRange(new LocalDate(2020, 11, 5), new LocalDate(2021, 1, 1));

        var original = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            foreach (var name in new[] { "en-US", "ar-SA", "th-TH" })
            {
                try
                {
                    System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(name);
                }
                catch (System.Globalization.CultureNotFoundException)
                {
                    continue;
                }

                Assert.Equal("ContentEffective { From = 2026-02-28, To = null }", effective.ToString());
                Assert.Equal("ParametersDateValue { Value = 2027-12-31 }", date.ToString());
                Assert.Equal("ParametersCycleDateRange { From = 2020-11-05, To = 2021-01-01 }", range.ToString());
            }
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = original;
        }
    }

    [Fact(DisplayName = "FR-01: a period is the one canonical spelling; any other spelling of the same length is rejected")]
    public void PeriodSpelling()
    {
        Assert.True(ParametersPeriod.TryParse("P1Y6M", out var eighteen));
        Assert.Equal(18, eighteen.TotalMonths);
        Assert.Equal("P1Y6M", eighteen.Text);
        Assert.Equal("P1Y6M", eighteen.ToString());
        Assert.Equal(new ParametersPeriod(0, 0, 30), ParametersPeriod.Parse("P30D"));
        Assert.Equal(new ParametersPeriod(0, 11, 0), ParametersPeriod.Parse("P11M"));
        Assert.Equal(new ParametersPeriod(30, 0, 0), ParametersPeriod.Parse("P30Y"));

        foreach (var text in new[] { "P12M", "P0D", "P0M", "P1W", "P1M1D", "P1Y12M", "P1Y0M", "-P1M", "P01M", "p6m", "P6M\n", "P", " P6M", "P1Y1D", "P10000D", string.Empty })
        {
            Assert.False(ParametersPeriod.TryParse(text, out _), "'" + text + "' should not parse");
        }

        Assert.False(ParametersPeriod.TryParse(null, out _));
        Assert.Throws<FormatException>(() => ParametersPeriod.Parse("P12M"));
    }
}
