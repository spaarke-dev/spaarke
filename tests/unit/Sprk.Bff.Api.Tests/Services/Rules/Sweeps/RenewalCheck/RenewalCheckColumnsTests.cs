using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;
using Column = Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckColumns;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>Task 405l: the columns the store writes are those the table has, and each takes only what its kind can hold.</summary>
public sealed class RenewalCheckColumnsTests
{
    [Fact]
    public void TheColumns_AreThoseOfTheTableScript_WithTheirKindsAndLengths()
    {
        var script = File.ReadAllText(ScriptPath());
        var scripted = Regex.Matches(script, @"Kind = '(?<kind>\w+)'; Column = '(?<column>\w+)'; Schema = '\w+'; Display = '[^']*'(?:; Max = (?<max>\d+))?")
            .Select(m => $"{m.Groups["column"].Value} {m.Groups["kind"].Value} {(m.Groups["max"].Success ? m.Groups["max"].Value : m.Groups["kind"].Value == "Id" ? "36" : "0")}")
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.NotEmpty(scripted);
        Assert.Equal(scripted, Column.All.Select(c => $"{c.Key} {c.Value.Kind} {c.Value.Length}").Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("sprk_kind", typeof(RenewalCheckRowKind))]
    [InlineData("sprk_mode", typeof(RenewalCheckMode))]
    [InlineData("sprk_sealcheck", typeof(RenewalYesNo))]
    [InlineData("sprk_sealalert", typeof(RenewalYesNo))]
    public void TheValuesOfAChoice_AreThoseOfTheTableScript(string column, Type values)
    {
        var labels = Regex.Match(File.ReadAllText(ScriptPath()), $@"Column = '{column}'[^@]*?Labels = @\((?<labels>[^)]*)\)").Groups["labels"].Value.Split(',');

        Assert.Equal(Enumerable.Range(100000000, labels.Length), Enum.GetValues(values).Cast<object>().Select(v => Convert.ToInt32(v, CultureInfo.InvariantCulture)));
    }

    public static TheoryData<string, object> Refused => new()
    {
        { Column.RightId, "Example right" },
        { Column.RightId, Guid.Empty },
        { Column.ReasonCode, "two words" },
        { Column.ReasonCode, "line\nbreak" },
        { Column.ReasonCode, "a|b" },
        { Column.ReasonCode, string.Empty },
        { Column.Member, new string('a', 33) },
        { Column.Period, -1 },
        { Column.Period, 12.5m },
        { Column.Period, "7" },
        { Column.DueDate, new DateTime(2026, 12, 8) },
        { Column.PassStartedOn, new LocalDate(2026, 12, 8) },
        { Column.Mode, 1 },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void AValueTheColumnDoesNotHold_IsRefused_AndIsNotInTheMessage(string column, object value)
    {
        var refused = Assert.Throws<ArgumentException>(() => Column.ValueOf(column, value));

        Assert.Contains(column, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Example", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AValueTheColumnHolds_IsGivenInItsStoredForm()
    {
        var id = Guid.NewGuid();
        Assert.Equal(id.ToString("D"), Column.ValueOf(Column.RightId, id));
        Assert.Equal("docketing/us/2027.Q1.1", Column.ValueOf(Column.Release, "docketing/us/2027.Q1.1"));
        Assert.Equal(0, Column.ValueOf(Column.CountEqual, 0));
        Assert.Equal((int)RenewalCheckMode.Raise, ((OptionSetValue)Column.ValueOf(Column.Mode, RenewalCheckMode.Raise)!).Value);
        Assert.Equal(new DateTime(2026, 12, 8), Column.ValueOf(Column.DueDate, new LocalDate(2026, 12, 8)));
        Assert.Equal(
            new DateTime(2026, 12, 8, 1, 2, 3, DateTimeKind.Utc),
            Column.ValueOf(Column.PassStartedOn, new DateTimeOffset(2026, 12, 8, 3, 2, 3, 456, TimeSpan.FromHours(2))));
        Assert.Null(Column.ValueOf(Column.Slot, null));
    }

    /// <summary>The ids are stored: a change of how they are computed would leave every stored row behind.</summary>
    [Fact]
    public void TheIdsAreFixed()
    {
        Assert.Equal(Guid.Parse("342f6179-e36d-5c2f-8b1c-ff54d022fa7b"), Column.RunStateId);
        Assert.Equal(Guid.Parse("72d47fb2-157d-50ed-bd09-b621c9893fb4"), Column.IdentityAlertId(RenewalCheckWorld.App));
        Assert.Equal(
            Guid.Parse("b8eba371-951c-57e9-a47e-9b57dda83c74"),
            Column.IdOf(RenewalCheckRowKind.Slot, RenewalCheckStore.KeyValues(new RenewalCheckKey(RenewalCheckWorld.App, "AU-PAT-ANNUITY"))));
    }

    private static string ScriptPath([CallerFilePath] string here = "")
    {
        var root = new DirectoryInfo(Path.GetDirectoryName(here)!);
        while (!Directory.Exists(Path.Combine(root.FullName, "scripts", "rules")))
            root = root.Parent!;
        return Path.Combine(root.FullName, "scripts", "rules", "Deploy-RenewalCheckTable.ps1");
    }
}
