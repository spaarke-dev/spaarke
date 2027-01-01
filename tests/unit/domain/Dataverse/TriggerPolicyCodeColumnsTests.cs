using FluentAssertions;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// Data-onboarding task 045: <see cref="TriggerPolicyCodeColumns"/> binds the codes of a trigger policy to the environment. Dataverse is in
/// memory (ADR-038 §2 path 6).
/// </summary>
public class TriggerPolicyCodeColumnsTests
{
    private static readonly TriggerPolicyCodeColumn Types = new(ReferenceTable.Name, ReferenceTable.MatchColumn);

    private readonly ReferenceTable _types = new();
    private readonly Dictionary<string, ColumnMetadata> _matter = new()
    {
        ["sprk_mattertype"] = ReferenceTable.LookupTo("sprk_mattertype"),
        ["sprk_matterstatus"] = new("sprk_matterstatus", "Picklist", true, false, null),
    };

    private List<TriggerPolicyCodeColumn> _lists = [Types];

    public TriggerPolicyCodeColumnsTests()
    {
        _types.Add("Patent");
        _types.Add("Design");
    }

    [Fact]
    public async Task ATestedLookup_GetsItsPlaceFromTheMapping_AndItsCodesInTheTablesSpelling()
    {
        _types.Add("Trade Mark  ");

        var policy = (await BindAsync("""{"code":"sprk_mattertype","in":["PATENT","Design","trade mark"]}""")).Policy!;

        policy.CodeColumns.Should().Equal(("sprk_matter", "sprk_mattertype", Types));
        policy.Tables["sprk_matter"].LiveWhen.Single().When.Single().Codes.Should().Equal("Patent", "Design", "Trade Mark");
        ImportTriggerPolicy.ParseApproved(policy.ToCanonicalJson(), policy.Hash).Should().NotBeNull();
        (await TriggerPolicyCodeColumns.CheckCodesAsync(Dataverse(), policy, default)).Should().BeEmpty("the pass asks the same");
    }

    /// <summary>A repeated code is accepted in a list, so two codes that become the same are too.</summary>
    [Fact]
    public async Task TwoCodesThatBecomeTheSame_BothStay() =>
        (await BindAsync("""{"code":"sprk_mattertype","notIn":["PATENT","patent"]}""")).Policy!
            .Tables["sprk_matter"].LiveWhen.Single().When.Single().Codes.Should().Equal("Patent", "Patent");

    [Fact]
    public async Task APolicyThatTestsNoLookup_KeepsItsTextAndHash_AndReadsNoRow()
    {
        var policy = Policy("""{"statusIn":["1"]}""");

        var bound = (await TriggerPolicyCodeColumns.BindAsync(Dataverse(), policy, (_, _) => throw new InvalidOperationException(), default)).Policy!;

        (bound.ToCanonicalJson(), bound.Hash).Should().Be((policy.ToCanonicalJson(), policy.Hash));
        _types.Queries.Should().BeEmpty();
    }

    /// <summary><c>statusIn</c> is a test of the status column and counts as one.</summary>
    [Fact]
    public async Task AStatusColumnThatIsALookup_IsBoundToo()
    {
        _matter["sprk_matterstatus"] = ReferenceTable.LookupTo("sprk_matterstatus");

        var policy = (await BindAsync("""{"statusIn":["design"]}""")).Policy!;

        policy.CodeColumnOf("sprk_matter", "sprk_matterstatus").Should().Be(Types);
        policy.Tables["sprk_matter"].LiveWhen.Single().When.Single().Codes.Should().Equal("Design");
    }

    [Theory]
    [InlineData("no code list", TriggerPolicyValidator.CodeListMissingCode)]
    [InlineData("two match columns", TriggerPolicyValidator.CodeListsDifferCode)]
    [InlineData("two tables", TriggerPolicyValidator.CodeListsDifferCode)]
    [InlineData("a lookup to another table", TriggerPolicyValidator.CodeColumnMismatchCode)]
    [InlineData("a match column that is no text", TriggerPolicyValidator.CodeColumnMismatchCode)]
    [InlineData("no match column", TriggerPolicyValidator.CodeColumnMismatchCode)]
    [InlineData("no state", TriggerPolicyValidator.CodeColumnMismatchCode)]
    [InlineData("no such code", TriggerPolicyValidator.CodeNotFoundCode)]
    [InlineData("an inactive row", TriggerPolicyValidator.CodeNotFoundCode)]
    [InlineData("two active rows", TriggerPolicyValidator.CodeAmbiguousCode)]
    [InlineData("two active rows in other letters", TriggerPolicyValidator.CodeAmbiguousCode)]
    public async Task ACodeThatCannotBeBound_MakesThePolicyInvalid(string what, string code)
    {
        switch (what)
        {
            case "no code list": _lists = []; break;
            case "two match columns": _lists = [Types, Types with { Column = "sprk_name" }]; break;
            case "two tables": _lists = [Types, Types with { Table = "sprk_practicearea_ref" }]; break;
            case "a lookup to another table": _matter["sprk_mattertype"] = ReferenceTable.LookupTo("sprk_mattertype", "sprk_practicearea_ref"); break;
            case "a match column that is no text": _types.Columns["sprk_code"] = _types.Columns["sprk_code"] with { AttributeType = "Integer" }; break;
            case "no match column": _types.Columns.Remove("sprk_code"); break;
            case "no state": _types.Columns.Remove("statecode"); break;
            case "no such code": _types.Change("Patent", "Another"); break;
            case "an inactive row": _types.Change("Patent", "Patent", active: false); break;
            case "two active rows": _types.Add("Patent"); break;
            default: _types.Add("PATENT"); break;
        }

        var result = await BindAsync("""{"code":"sprk_mattertype","in":["Design","Patent"]}""");

        result.Policy.Should().BeNull();
        var error = result.Errors.Should().ContainSingle().Which;
        (error.Code, error.Table, error.Column).Should().Be((code, "sprk_matter", "sprk_mattertype"));
        error.Message.Should().NotContain("Patent").And.NotContain("Design");
    }

    [Fact]
    public async Task AnInactiveRowBesideTheActiveOne_IsNoSecondRow()
    {
        _types.Add("Patent", active: false);

        (await BindAsync("""{"code":"sprk_mattertype","in":["Patent"]}""")).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task TwoListsWithOnePlace_AreOne()
    {
        _lists = [Types, Types with { }];

        (await BindAsync("""{"code":"sprk_mattertype","in":["Patent"]}""")).IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData("sprk_code", "Lookup", null)]
    [InlineData("sprk_name", "Lookup", TriggerPolicyValidator.CodeColumnMismatchCode)] // not the mapping's
    [InlineData("sprk_code", "Picklist", TriggerPolicyValidator.CodeColumnMismatchCode)] // a section for a column that is no lookup
    public async Task ADocumentThatNamesItsOwnPlace_NamesTheMappings(string column, string type, string? code)
    {
        _matter["sprk_mattertype"] = _matter["sprk_mattertype"] with { AttributeType = type };
        var policy = Policy("""{"code":"sprk_mattertype","in":["Patent"]}""", column);

        var result = await TriggerPolicyCodeColumns.BindAsync(Dataverse(), policy, (_, _) => _lists, default);

        result.Errors.Select(error => error.Code).Should().Equal(code is null ? [] : [code]);
    }

    /// <summary>Only a type whose value is its own code is compared. No table of a load has a code column of another type.</summary>
    [Theory]
    [InlineData("Picklist", true)]
    [InlineData("Status", true)]
    [InlineData("State", true)]
    [InlineData("String", true)]
    [InlineData("Memo", true)]
    [InlineData("Boolean", false)]
    [InlineData("Decimal", false)]
    [InlineData("Integer", false)]
    [InlineData("Uniqueidentifier", false)]
    [InlineData("Money", false)]
    [InlineData("DateTime", false)]
    [InlineData("Customer", false)]
    [InlineData("Owner", false)]
    [InlineData(null, false)]
    [InlineData("missing", false)]
    public async Task ATypeWithoutACode_IsRefused(string? type, bool accepted)
    {
        if (type == "missing") _matter.Remove("sprk_mattertype");
        else _matter["sprk_mattertype"] = new("sprk_mattertype", type, true, false, null);

        var result = await BindAsync("""{"code":"sprk_mattertype","in":["Patent"]}""");

        result.Errors.Select(error => error.Code).Should().Equal(accepted ? [] : [TriggerPolicyValidator.CodeTypeUnsupportedCode]);
    }

    /// <summary>Without the mapping, a tested lookup that the policy does not place is refused; one that no rule tests is not.</summary>
    [Fact]
    public async Task ALookupWithoutItsPlace_IsRefusedWhenARuleTestsIt()
    {
        Task<IReadOnlyDictionary<string, ColumnMetadata>> MetadataOf(string _) => Task.FromResult<IReadOnlyDictionary<string, ColumnMetadata>>(_matter);

        (await TriggerPolicyCodeColumns.CheckColumnsAsync(Policy("""{"code":"sprk_mattertype","in":["Patent"]}"""), MetadataOf))
            .Select(error => error.Code).Should().Equal(TriggerPolicyValidator.CodeColumnMissingCode);
        (await TriggerPolicyCodeColumns.CheckColumnsAsync(Policy("""{"statusIn":["1"]}"""), MetadataOf)).Should().BeEmpty();
    }

    [Fact]
    public async Task OnlyTheCodesOfTheRulesAreAskedFor_AndEveryPageIsRead()
    {
        var codes = Enumerable.Range(0, 600).Select(i => $"T{i}").ToArray();
        foreach (var code in codes)
        {
            _types.Add(code);
        }

        _types.RowsPerPage = 400;

        var result = await BindAsync($$"""{"code":"sprk_mattertype","in":[{{string.Join(",", codes.Select(code => $"\"{code}\""))}}]}""");

        result.IsValid.Should().BeTrue();
        _types.Asked.Should().HaveCount(3, "500 codes in two pages and 100 in one");
        _types.Asked.SelectMany(asked => asked).Distinct().Should().BeEquivalentTo(codes);
        _types.Queries.Should().OnlyContain(query => query.ColumnSet.Columns.Single() == ReferenceTable.MatchColumn);
    }

    /// <summary>A rule of another table with the same reference table, and a stamp rule, are bound alike.</summary>
    [Fact]
    public async Task EveryRuleIsBound()
    {
        var policy = ImportTriggerPolicy.Parse(
            """
            {"schemaVersion":1,"default":"baseline","columns":{"sprk_matter":{"sprk_mattertype":"code"},"sprk_project":{"sprk_mattertype":"code"}},
             "tables":{"sprk_matter":{"dontMonitorWhen":[{"name":"a","when":[{"code":"sprk_mattertype","in":["DESIGN"]}]}]},
                       "sprk_project":{"liveWhen":[{"name":"b","when":[]},{"name":"c","when":[{"code":"sprk_mattertype","in":["PATENT"]}]}]}}}
            """);

        var bound = (await TriggerPolicyCodeColumns.BindAsync(Dataverse(), policy, (_, _) => _lists, default)).Policy!;

        bound.Tables["sprk_matter"].DontMonitorWhen.Single().When.Single().Codes.Should().Equal("Design");
        bound.Tables["sprk_project"].LiveWhen[1].When.Single().Codes.Should().Equal("Patent");
        bound.CodeColumns.Should().HaveCount(2);
    }

    private Task<TriggerPolicyValidationResult> BindAsync(string predicate) =>
        TriggerPolicyCodeColumns.BindAsync(Dataverse(), Policy(predicate), (_, _) => _lists, CancellationToken.None);

    private static ImportTriggerPolicy Policy(string predicate, string? matchColumn = null) => ImportTriggerPolicy.Parse(
        "{" + (matchColumn is null ? "" : $$""" "codeColumns":{"sprk_matter":{"sprk_mattertype":{"column":"{{matchColumn}}","table":"sprk_mattertype_ref"} } }, """)
        + """ "schemaVersion":1,"default":"baseline","columns":{"sprk_matter":{"sprk_mattertype":"code","sprk_matterstatus":"status"}},"""
        + """ "tables":{"sprk_matter":{"liveWhen":[{"name":"r","when":[PREDICATE]}]}}}""".Replace("PREDICATE", predicate, StringComparison.Ordinal));

    private IGenericEntityService Dataverse()
    {
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(d => d.GetColumnMetadataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, CancellationToken _) => table == ReferenceTable.Name ? _types.Columns : _matter);
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => _types.Answer(query));
        return dataverse.Object;
    }
}
