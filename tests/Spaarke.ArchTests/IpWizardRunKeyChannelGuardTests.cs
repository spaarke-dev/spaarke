using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 037b (uac-r2 b2b pass 1, F4 (b)): the family wizard's run-key columns on <c>sprk_ipright</c>
/// (<see cref="IpWizardRunKeyRoute.Columns"/>) are writer-only and mapping-protected, and the one channel past that refusal is
/// <see cref="RecordCreationRequest.IpWizardRunKey"/>. Only <see cref="IpWizardMemberWriter.CreateAsync"/> may set it.
/// </summary>
/// <remarks>
/// <para><b>Why IL.</b> <see cref="IlCallScan"/> reads compiled method references, so a setter inside an async state machine, a lambda or an
/// object initialiser counts, and a comment, string or <c>nameof</c> does not.</para>
/// <para><b>Maintenance.</b> A second setter needs a uac-r2 review first: the route lifts a writer-only refusal. Add it to
/// <see cref="AllowedSetters"/> with the review's reference. Controls: <see cref="Detector_MustFireAndMustNotFire"/> runs the same detector
/// over the <c>IpRunKeyControl*</c> fixtures. Enforced by: this guard (CI and the Stop hook).</para>
/// </remarks>
public sealed class IpWizardRunKeyChannelGuardTests
{
    private const string RouteSetter = "set_" + nameof(RecordCreationRequest.IpWizardRunKey);

    /// <summary>The one setter (type, method), reviewed by uac-r2 (b2b pass 1, F4 (b)).</summary>
    private static readonly (Type Type, string Method)[] AllowedSetters = [(typeof(IpWizardMemberWriter), nameof(IpWizardMemberWriter.CreateAsync))];

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    [Fact(DisplayName = "037b F4 (b): only IpWizardMemberWriter.CreateAsync sets RecordCreationRequest.IpWizardRunKey")]
    public void OnlyTheMemberWriterSetsTheRunKeyRoute()
    {
        var setters = Setters(BffTypes.Value);

        Assert.True(setters.All(s => AllowedSetters.Contains(s)),
            "RecordCreationRequest.IpWizardRunKey lifts the writer-only refusal of the right's run-key columns; only the wizard member writer may " +
            "set it (uac-r2 b2b pass 1, F4 (b)). Found:\n" + string.Join("\n", setters.Select(s => $"{s.Type.FullName}.{s.Method}")));
        Assert.Contains(setters, s => AllowedSetters.Contains(s)); // the guard is armed: the writer is found setting it
    }

    [Fact(DisplayName = "037b F4 (b): the run-key columns are writer-only and mapping-protected on the right")]
    public void TheRunKeyColumns_AreWriterOnly_AndMappingProtected()
    {
        var rule = RecordTableRules.Get("sprk_ipright");
        foreach (var column in IpWizardRunKeyRoute.Columns)
        {
            Assert.Contains(column, rule.WriterOnlyColumns);
            Assert.Contains(column, rule.MappingProtectedColumns);
        }

        Assert.Equal(["sprk_filingbatchid", "sprk_wizardmemberkey"], IpWizardRunKeyRoute.Columns);
    }

    [Fact(DisplayName = "037b F4 (b) guard controls: a setter outside the writer fires (directly, in a lambda); naming the route does not")]
    public void Detector_MustFireAndMustNotFire()
    {
        foreach (var type in new[] { typeof(IpRunKeyControlDirectSetter), typeof(IpRunKeyControlLambdaSetter) })
        {
            var found = Setters(IlCallScan.WithNested(type));
            Assert.True(found.Count > 0 && found.All(s => !AllowedSetters.Contains(s)), type.Name + " must fire");
        }

        Assert.Empty(Setters(IlCallScan.WithNested(typeof(IpRunKeyControlNameOnly))));
    }

    private static IReadOnlyList<(Type Type, string Method)> Setters(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(RecordCreationRequest) && r.Target.Name == RouteSetter)
            .Select(r => (IlCallScan.Outermost(r.Caller), IlCallScan.SourceMethodName(r.Caller, r.CallerMethod)))
            .ToArray();
}

// Compiled control fixtures for IpWizardRunKeyChannelGuardTests.Detector_MustFireAndMustNotFire. Never run; only their IL is read.

/// <summary>MUST FIRE: sets the run-key route outside the member writer.</summary>
internal static class IpRunKeyControlDirectSetter
{
    internal static RecordCreationRequest Build(RecordCreationPayload payload) =>
        new("sprk_ipright", payload) { IpWizardRunKey = new IpWizardRunKeyRoute(Guid.NewGuid(), "k") };
}

/// <summary>MUST FIRE: sets the run-key route inside a lambda.</summary>
internal static class IpRunKeyControlLambdaSetter
{
    internal static Func<RecordCreationRequest> Build(RecordCreationRequest request) =>
        () => request with { IpWizardRunKey = new IpWizardRunKeyRoute(Guid.NewGuid(), "k") };
}

/// <summary>MUST NOT FIRE: only names the route.</summary>
internal static class IpRunKeyControlNameOnly
{
    internal static string Name() => nameof(RecordCreationRequest.IpWizardRunKey) + nameof(IpWizardMemberWriter.CreateAsync);
}
