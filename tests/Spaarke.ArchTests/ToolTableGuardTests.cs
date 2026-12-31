using Mono.Cecil;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Every AI tool that can send a request to Dataverse is listed here. One that takes the table from the model asks
/// <c>ToolExcludedTables</c>; one that does not ask names its tables in its own code. A new tool belongs to one of the two.
/// Same IL scan as <see cref="SessionFileTextReaderGuardTests"/>; it sees what a tool calls itself, not what a service it uses calls.
/// </summary>
public sealed class ToolTableGuardTests
{
    private const string Handler = "Sprk.Bff.Api.Services.Ai.IToolHandler";
    private const string ExcludedTables = "Sprk.Bff.Api.Services.Ai.Handlers.Dataverse.ToolExcludedTables";
    private const string Handlers = "Sprk.Bff.Api.Services.Ai.Handlers.";

    /// <summary>Takes a table from the model: must ask the list.</summary>
    private static readonly string[] TableFromModel =
    [
        Handlers + "DataverseCreateRecordHandler",
        Handlers + "DataverseDeleteRecordHandler",
        Handlers + "DataverseDescribeHandler",
        Handlers + "DataverseReadQueryHandler",
        Handlers + "DataverseSearchDataHandler",
        Handlers + "DataverseUpdateRecordHandler",
        Handlers + "GridOverviewHandler",
    ];

    /// <summary>Names its tables in its own code; the model gives values only.</summary>
    private static readonly string[] FixedTables =
    [
        Handlers + "EmailDraftToolHandler",
        Handlers + "SendWorkspaceArtifactHandler",
    ];

    [Fact(DisplayName = "Every AI tool that reaches Dataverse is listed, and no entry is stale")]
    public void EveryToolIsListed()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

        var tools = module.Types.Where(t => IsTool(t) && ReachesDataverse(t))
            .Select(t => t.FullName).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(TableFromModel.Concat(FixedTables).Order(StringComparer.Ordinal), tools);
    }

    [Fact(DisplayName = "Every AI tool that takes a table from the model asks the list of excluded tables, and only those do")]
    public void EveryToolWithATableFromTheModelAsksTheList()
    {
        using var module = ModuleDefinition.ReadModule(typeof(Program).Assembly.Location);

        Assert.All(TableFromModel, name => Assert.True(Calls(module.GetType(name), AsksTheList), name));
        Assert.All(FixedTables, name => Assert.False(Calls(module.GetType(name), AsksTheList), name));
    }

    [Theory(DisplayName = "The scan finds each way to Dataverse, also in a lambda or a held service, and nothing in a type without one")]
    [InlineData(typeof(ToolTableControls.Client), true)]
    [InlineData(typeof(ToolTableControls.InLambda), true)]
    [InlineData(typeof(ToolTableControls.HeldService), true)]
    [InlineData(typeof(ToolTableControls.SharedLibrary), true)]
    [InlineData(typeof(ToolTableControls.None), false)]
    public void Controls(Type control, bool reaches)
    {
        using var module = ModuleDefinition.ReadModule(control.Assembly.Location);
        var type = module.GetType(control.FullName!.Replace('+', '/'));

        Assert.Equal(reaches, ReachesDataverse(type));
        Assert.False(Calls(type, AsksTheList));
    }

    /// <summary>A tool, also one that gets the interface from a base class.</summary>
    private static bool IsTool(TypeDefinition type)
    {
        for (var t = type; t is { IsInterface: false }; t = t.BaseType is TypeDefinition b ? b : null)
        {
            if (t.Interfaces.Any(i => i.InterfaceType.FullName == Handler))
            {
                return !type.IsAbstract;
            }
        }

        return false;
    }

    private static bool ReachesDataverse(TypeDefinition type) =>
        type.Fields.Any(f => IsWayToDataverse(f.FieldType))
        || type.Methods.SelectMany(m => m.Parameters).Any(p => IsWayToDataverse(p.ParameterType))
        || Calls(type, m => IsWayToDataverse(m.DeclaringType))
        || type.NestedTypes.Any(ReachesDataverse);

    private static bool IsWayToDataverse(TypeReference type) => type.FullName
        is "Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient"
        or "Sprk.Bff.Api.Services.RecordCreation.RecordCreationService"
        or "Sprk.Bff.Api.Services.Records.RecordUpdateService"
        or "Microsoft.PowerPlatform.Dataverse.Client.ServiceClient"
        || (type.Namespace == "Spaarke.Dataverse" && type.Name.StartsWith('I') && type.Name.EndsWith("Service", StringComparison.Ordinal));

    private static bool AsksTheList(MethodReference m) => m.DeclaringType.FullName == ExcludedTables;

    private static bool Calls(TypeDefinition type, Func<MethodReference, bool> match) =>
        type.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions).Any(i => i.Operand is MethodReference m && match(m))
        || type.NestedTypes.Any(t => Calls(t, match));
}

/// <summary>Controls for <see cref="ToolTableGuardTests"/>; never called.</summary>
internal static class ToolTableControls
{
    internal static class Client
    {
        internal static Task Read(IServiceProvider services, string table) =>
            ((Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient)services.GetService(typeof(string))!).GetAsync(table, default);
    }

    internal static class InLambda
    {
        internal static Func<string, Task> Read(object client) =>
            table => ((Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient)client).DeleteAsync(table, default);
    }

    internal sealed class HeldService
    {
        internal Sprk.Bff.Api.Services.Records.RecordUpdateService? Updates { get; set; }
    }

    internal static class SharedLibrary
    {
        internal static object? Read(global::Spaarke.Dataverse.IGenericEntityService service) => service;
    }

    internal static class None
    {
        internal static string Read(string table) => table.Trim();
    }
}
