using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using Spaarke.Dataverse.Invariants;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 414c: what the library <c>Spaarke.Rules.Data</c> never asks of an event. <see cref="BffOnly"/> are the columns of an engine row that only the BFF reads;
/// the library neither selects them nor finds or orders rows by them. An event's Access Permission is asked for in one list only, the one that decides whether a row may be read.
/// </summary>
/// <remarks>
/// <para><b>How.</b> (1) The compiled texts of the library, so a constant of another assembly counts like a text of its own. (2) The lists the reader asks with, as they are at run time,
/// so a column that comes with a shared list counts too. (3) The source names no shared list of the engine's columns. That a read never asks for every column is held by
/// <see cref="RulesDataLibrarySurfaceGuardTests"/> (no <c>ColumnSet(bool)</c>).</para>
/// <para><b>One name is used twice:</b> <c>sprk_runid</c> is also the key of a wizard run (<c>IpWizardRunRows</c>), and is named there only. (4) So the compiled methods of the types
/// about events (<c>RulesEvent*</c>) are looked at for all six, which sees a constant of another type too.</para>
/// <para>Enforced by: this guard (CI and the Stop hook), with must-fire and must-not-fire controls.</para>
/// <para><b>Maintenance.</b> A failure means: leave the column out, and say "not checked" where it would be needed. ADR-028.</para>
/// </remarks>
public sealed class RulesEventColumnGuardTests
{
    /// <summary>The columns of an engine row that only the BFF reads.</summary>
    private static readonly string[] BffOnly =
        ["sprk_engineseal", "sprk_runid", "sprk_confirmationstate", "sprk_confidenceband", "sprk_completionoutcome", "sprk_fieldprovenance"];

    private const string WizardRunFile = "IpWizardRunRows.cs";

    private static readonly Regex RunId = new(@"sprk_runid", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex SharedLists = new(@"\bEventWriterOnlyColumns\b|\bEngineEventColumns\b|\bEngineRowSeal\b", RegexOptions.CultureInvariant);

    private static string[] Named(IEnumerable<string> texts, IEnumerable<string> columns) =>
        [.. columns.Where(c => texts.Any(t => t.Contains(c, StringComparison.OrdinalIgnoreCase))).Order(StringComparer.Ordinal)];

    /// <summary>Every text in the compiled code of the library.</summary>
    private static IReadOnlyList<string> CompiledTexts()
    {
        using var file = new PEReader(File.OpenRead(RulesDataLibrary.Assembly.Location));
        var reader = file.GetMetadataReader();
        var texts = new List<string>();
        for (var handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = reader.GetNextHandle(handle))
            texts.Add(reader.GetUserString(handle));
        return texts;
    }

    private static string[] OutsideTheWizardRun(IEnumerable<(string File, string Text)> files) =>
        [.. files.Where(f => f.File != WizardRunFile && RunId.IsMatch(f.Text)).Select(f => f.File)];

    private static IReadOnlyList<(string File, string Text)> Sources() =>
        [.. RulesDataLibrary.SourceFiles().Select(f => (Path.GetFileName(f), NoTrackedChangeParserOutsideComposeGuardTests.StripComments(SourceScan.ReadText(f))))];

    [Fact(DisplayName = "414c: the compiled library names no column of an event that only the BFF reads")]
    public void TheLibrary_NamesNone()
    {
        var texts = CompiledTexts();
        Assert.Contains("sprk_intentkey", texts);

        Assert.Empty(Named(texts, BffOnly.Except(["sprk_runid"])));
        Assert.Empty(OutsideTheWizardRun(Sources()));
    }

    /// <summary>"method: column" for every method of <paramref name="types"/> that holds the name of one.</summary>
    private static string[] InMethods(IEnumerable<Type> types) =>
        [.. EngineRowSealGuardTests.UsesIn(types).Where(u => u.Text is not null)
            .SelectMany(u => Named([u.Text!], BffOnly).Select(column => $"{u.Method.Split('.')[^1]}: {column}")).Distinct().Order(StringComparer.Ordinal)];

    private static Type[] EventTypes() =>
        [.. RulesDataLibrary.Types.Where(t => IlCallScan.Outermost(t).Name.StartsWith("RulesEvent", StringComparison.Ordinal))];

    [Fact(DisplayName = "414c: no method of the library's types about events holds the name of a column that only the BFF reads, its run id included")]
    public void TheTypesAboutEvents_HoldNone()
    {
        Assert.Contains(typeof(RulesEventPageReader), EventTypes());
        Assert.Empty(InMethods(EventTypes()));
    }

    [Fact(DisplayName = "414c control: a method that takes the run id from another type's constant fires")]
    public void AConstantOfAnotherType_Fires() =>
        Assert.Equal<string>([$"{nameof(RunIdProbe.Filter)}: sprk_runid"], InMethods([typeof(RunIdProbe)]));

    /// <summary>MUST FIRE. Never run; only its compiled code is read.</summary>
    private static class RunIdProbe
    {
        internal static string Filter() => IpWizardRunRows.RunIdColumn;
    }

    [Fact(DisplayName = "414c: the lists an event is read with hold no column that only the BFF reads, and its Access Permission is in the first list only")]
    public void TheLists_HoldNone()
    {
        var permission = RecordColumnSets.AccessPermissionColumn;
        Assert.Empty(Named([.. RulesEventColumns.RestrictionColumns, .. RulesEventColumns.FactColumns, .. IpFactReadList.ByTable[RulesEventColumns.Table]], BffOnly));
        Assert.Contains(permission, RulesEventColumns.RestrictionColumns);
        Assert.DoesNotContain(permission, RulesEventColumns.FactColumns);
    }

    [Fact(DisplayName = "414c: the library takes no list of the engine's columns from elsewhere")]
    public void TheLibrary_TakesNoSharedList() =>
        Assert.Empty(Sources().Where(s => SharedLists.IsMatch(s.Text)).Select(s => s.File));

    [Theory(DisplayName = "414c control: each column fires, in a text, in a condition and in FetchXML")]
    [InlineData("sprk_engineseal")]
    [InlineData("sprk_runid")]
    [InlineData("sprk_confirmationstate")]
    [InlineData("sprk_confidenceband")]
    [InlineData("sprk_completionoutcome")]
    [InlineData("sprk_fieldprovenance")]
    public void EachColumn_Fires(string column)
    {
        Assert.Contains(column, BffOnly);
        Assert.Equal<string>([column], Named([column], BffOnly));
        Assert.Equal<string>([column], Named([$"<condition attribute='{column}' operator='null'/>"], BffOnly));
    }

    [Fact(DisplayName = "414c control: the run id outside the wizard run and a shared list fire; the wizard run, a comment and other columns do not")]
    public void TheSourceChecks_FireAndStaySilent()
    {
        Assert.Equal<string>(["Other.cs"], OutsideTheWizardRun([("Other.cs", "const string A = \"sprk_runid\";"), (WizardRunFile, "const string A = \"sprk_runid\";")]));
        Assert.Matches(SharedLists, "[.. RecordColumnSets.EventWriterOnlyColumns]");
        Assert.DoesNotMatch(SharedLists, NoTrackedChangeParserOutsideComposeGuardTests.StripComments("// EngineEventColumns\r\nvar a = RulesEventColumns.Table;"));
        Assert.Empty(Named(["sprk_intentkey", "sprk_engineright"], BffOnly));
    }
}
