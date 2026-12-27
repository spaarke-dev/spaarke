using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;

/// <summary>
/// spaarke-rules-engine-r1 task 500b: <see cref="CandidateRow.HasCandidateStamps"/> decides from the columns a read of the seal check has selected
/// (<see cref="EngineRowSeal.ReadColumns"/>). Which columns it asks for is recorded from the row it reads, not listed here.
/// </summary>
public sealed class CandidateStampColumnsTests
{
    /// <summary>The columns that are empty on a good candidate: leaving one out of the row changes nothing.</summary>
    private static readonly string[] EmptyOnACandidate =
    [
        "sprk_rulekey", "sprk_ruleversion", "sprk_releaseid", "sprk_contenthash", "sprk_sourceaction", "sprk_memberkey", "sprk_blockid",
        "sprk_closuregroup", "sprk_basedate", "sprk_officetimezone", "createdonbehalfby", "sprk_createdbyperson",
    ];

    /// <summary>A good candidate's row as a read of <see cref="EngineRowSeal.ReadColumns"/> answers it.</summary>
    private static Entity ReadWithTheSealColumns()
    {
        var world = new CandidateWorld();
        world.Seed(Cand.Candidate());
        var stored = world.Rows.Single();
        var read = new Entity(stored.LogicalName, stored.Id);
        foreach (var column in EngineRowSeal.ReadColumns.Where(stored.Attributes.ContainsKey))
            read[column] = stored[column];
        return read;
    }

    private static IReadOnlyList<string> Asked()
    {
        var row = ReadWithTheSealColumns();
        var recorded = RecordedColumns.Of(row);
        CandidateRow.HasCandidateStamps(row, CandidateWorld.App).Should().BeTrue("the seal check's columns are all it needs");
        return [.. recorded.Asked.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    [Fact(DisplayName = "500b must-fire: every column the proof of a candidate's stamps asks for is one the seal check's read selects")]
    public void EveryColumnAskedFor_IsRead()
    {
        var asked = Asked();

        asked.Should().Contain(["createdby", "sprk_engineseal", "sprk_eventtypecode"], "the row records what is asked of it");
        asked.Should().BeSubsetOf(EngineRowSeal.ReadColumns);
    }

    public static TheoryData<string> AskedColumns() => new(Asked());

    [Theory(DisplayName = "500b must-fire: a row without one of the columns the proof asks for is not proven; a column that is empty on a good candidate makes no difference")]
    [MemberData(nameof(AskedColumns))]
    public void ARowWithoutOneOfThem_IsNotProven(string column)
    {
        var row = ReadWithTheSealColumns();
        row.Attributes.ContainsKey(column).Should().Be(!EmptyOnACandidate.Contains(column));

        row.Attributes.Remove(column);

        CandidateRow.HasCandidateStamps(row, CandidateWorld.App).Should().Be(EmptyOnACandidate.Contains(column));
    }

    /// <summary>The columns of a row, which writes down each one that is looked up.</summary>
    private sealed class RecordedColumns(IDictionary<string, object> columns) : IDictionary<string, object>
    {
        internal List<string> Asked { get; } = [];

        /// <summary>Puts a recorder over <paramref name="row"/>'s own columns.</summary>
        internal static RecordedColumns Of(Entity row)
        {
            var field = typeof(DataCollection<string, object>).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                .Single(f => f.FieldType == typeof(IDictionary<string, object>));
            var recorded = new RecordedColumns((IDictionary<string, object>)field.GetValue(row.Attributes)!);
            field.SetValue(row.Attributes, recorded);
            return recorded;
        }

        private string Note(string column)
        {
            Asked.Add(column);
            return column;
        }

        public bool TryGetValue(string key, [MaybeNullWhen(false)] out object value) => columns.TryGetValue(Note(key), out value);

        public bool ContainsKey(string key) => columns.ContainsKey(Note(key));

        public object this[string key] { get => columns[Note(key)]; set => throw NotRead(); }

        // Reading the row as a whole would hide which column is meant.
        public ICollection<string> Keys => throw NotRead();

        public ICollection<object> Values => throw NotRead();

        public int Count => throw NotRead();

        public bool IsReadOnly => false;

        public bool Contains(KeyValuePair<string, object> item) => throw NotRead();

        public IEnumerator<KeyValuePair<string, object>> GetEnumerator() => throw NotRead();

        IEnumerator IEnumerable.GetEnumerator() => throw NotRead();

        public void CopyTo(KeyValuePair<string, object>[] array, int arrayIndex) => throw NotRead();

        public void Add(string key, object value) => throw NotRead();

        public void Add(KeyValuePair<string, object> item) => throw NotRead();

        public bool Remove(string key) => throw NotRead();

        public bool Remove(KeyValuePair<string, object> item) => throw NotRead();

        public void Clear() => throw NotRead();

        private static InvalidOperationException NotRead() => new("The proof looks columns up one by one and changes nothing.");
    }
}
