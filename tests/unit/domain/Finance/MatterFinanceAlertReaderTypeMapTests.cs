using System.Reflection;
using FluentAssertions;
using Sprk.Bff.Api.Services.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Finance;

/// <summary>
/// ebilling-r1 task 201 fix round 1 (K4): <see cref="MatterFinanceAlertReader.Map"/> lists a row only when its policy's compared column has an entry
/// in <see cref="MatterFinanceAlertReader.TypeByComparedField"/>. A fourth derived column added to <see cref="FinanceBaseValues"/> without an entry
/// would make <c>FinanceSignalPolicies</c> admit its policy and <c>Map</c> then drop every row of it, with nothing failing. This pins the map's key set
/// to the derived columns, so that change fails here instead. Maintain-class (ADR-038): pure logic.
/// </summary>
public class MatterFinanceAlertReaderTypeMapTests
{
    [Fact(DisplayName = "201 K4: TypeByComparedField's keys are exactly FinanceBaseValues' derived columns (spend, budget, utilization)")]
    public void TypeByComparedField_KeysAreExactlyTheDerivedColumns()
    {
        MatterFinanceAlertReader.TypeByComparedField.Keys.Should().BeEquivalentTo(
            [FinanceBaseValues.SpendColumn, FinanceBaseValues.BudgetColumn, FinanceBaseValues.UtilizationColumn]);
        MatterFinanceAlertReader.TypeByComparedField.Keys.Should().OnlyContain(
            column => FinanceBaseValues.IsDerived(FinanceBaseValues.MatterEntity, column) && FinanceBaseValues.IsDerived(FinanceBaseValues.ProjectEntity, column),
            "every key is a derived column of a matter and of a project");
    }

    [Fact(DisplayName = "201 K4: every public column constant of FinanceBaseValues that IsDerived has a TypeByComparedField entry")]
    public void EveryDerivedColumnConstant_HasATypeEntry()
    {
        var derived = typeof(FinanceBaseValues)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(f => f is { IsLiteral: true, IsInitOnly: false } && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Where(column => FinanceBaseValues.IsDerived(FinanceBaseValues.MatterEntity, column))
            .ToList();

        derived.Should().NotBeEmpty("the scan finds the derived column constants (control)");
        MatterFinanceAlertReader.TypeByComparedField.Keys.Should().Contain(derived,
            "a derived column without a type would be admitted as a finance policy and then dropped by Map");
    }

    [Fact(DisplayName = "201 K4: the types are the SpendSignalDto.SignalType vocabulary")]
    public void TypeValues_AreTheDocumentedVocabulary() =>
        MatterFinanceAlertReader.TypeByComparedField.Values.Should().BeEquivalentTo("Spend", "Budget", "Utilization");
}
