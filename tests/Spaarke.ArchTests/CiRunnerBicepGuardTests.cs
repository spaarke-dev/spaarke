using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ci-self-hosting-r1 NFR-04 (project CLAUDE.md "Binding rules"): a CI runner VM holds no Azure identity and accepts no
/// inbound traffic. A CI job runs whatever a branch contains, so an identity or a role on the VM is that identity or role
/// for every job, and an open port is a way onto the machine.
/// </summary>
/// <remarks>
/// <para>Scans the source of <c>ci-runner-vm.bicep</c>, <c>ci-runner-alerts.bicep</c> and <c>stacks/ci-runners.bicep</c>,
/// comments removed: no <c>identity</c> property; no role assignment, and no module other than the two scanned here (a
/// role assignment in another module would be out of the scan's sight); no security rule that lets traffic in; an
/// explicit deny-all inbound rule.</para>
/// <para><b>MAINTENANCE PROCEDURE</b>: a failure names the file and what it declares. Remove it — do not add an exemption:
/// a CI job that needs Azure, or a runner that needs an open port, is a design question for the owner (design §6.2). A new
/// Bicep file of the runner stack is added to <see cref="RunnerTemplates"/> and to the module rule.</para>
/// <para>Per <c>tests/CLAUDE.md</c> "Structural fitness functions" this file is MAINTAIN-class.</para>
/// </remarks>
public class CiRunnerBicepGuardTests
{
    private const string ModulePath = "infrastructure/bicep/modules/ci-runner-vm.bicep";
    private const string StackPath = "infrastructure/bicep/stacks/ci-runners.bicep";
    private const string AlertsPath = "infrastructure/bicep/modules/ci-runner-alerts.bicep";

    /// <summary>How the stack refers to the scanned modules, in the order it declares them.</summary>
    private static readonly string[] ScannedModuleReferences =
        ["../modules/ci-runner-vm.bicep", "../modules/ci-runner-alerts.bicep"];

    private static readonly string[] RunnerTemplates = [ModulePath, AlertsPath, StackPath];

    /// <summary>A Bicep string (kept) or comment (removed). Strings are matched so a <c>//</c> inside one is not a comment.</summary>
    private static readonly Regex StringOrComment = new(
        @"(?<string>'''[\s\S]*?'''|'(?:\\.|[^'\\\r\n])*')|//[^\n]*|/\*[\s\S]*?\*/", RegexOptions.Compiled);

    private static readonly Regex IdentityProperty = Property("identity");
    private static readonly Regex AccessProperty = Property("access");

    private static readonly Regex RoleAssignment = new(
        @"Microsoft\.Authorization/roleAssignments", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ModuleDeclaration = new(
        @"^\s*module\s+\w+\s+'(?<path>[^']*)'", RegexOptions.Compiled | RegexOptions.Multiline);

    // ---- the committed templates ------------------------------------------------------------------------------

    [Fact]
    public void CiRunnerTemplates_DeclareNoManagedIdentity()
    {
        Assert.Contains("'Microsoft.Compute/virtualMachines@", Read(ModulePath), StringComparison.Ordinal);

        AssertNoViolations(IdentityViolations);
    }

    [Fact]
    public void CiRunnerTemplates_DeclareNoRoleAssignment()
    {
        // The scan sees the stack's module calls.
        Assert.Equal(ScannedModuleReferences, ModuleDeclaration.Matches(Read(StackPath)).Select(m => m.Groups["path"].Value));

        AssertNoViolations(RoleAssignmentViolations);
    }

    [Fact]
    public void CiRunnerTemplates_AllowNoInboundTraffic_AndDenyItExplicitly()
    {
        Assert.True(HasDenyAllInbound(Read(ModulePath)), $"{ModulePath} has no explicit deny-all inbound security rule, so the Azure default allow rules apply.");

        AssertNoViolations(InboundAllowViolations);
    }

    // ---- must-fire controls ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("resource vm 'Microsoft.Compute/virtualMachines@2024-07-01' = {\n  name: 'x'\n  identity: { type: 'SystemAssigned' }\n}")]
    [InlineData("resource vm 'Microsoft.Compute/virtualMachines@2024-07-01' = {\n  identity: {\n    type: 'UserAssigned'\n    userAssignedIdentities: { '${uami.id}': {} }\n  }\n}")]
    [InlineData("var props = union(base, { identity: vmIdentity })")]
    [InlineData("  'identity' : vmIdentity")]
    public void IdentityRule_FlagsAnIdentity(string bicep)
    {
        Assert.NotEmpty(IdentityViolations(WithoutComments(bicep)));
    }

    [Theory]
    [InlineData("resource grant 'Microsoft.Authorization/roleAssignments@2022-04-01' = {\n  properties: { principalId: vm.identity.principalId }\n}")]
    [InlineData("module grant '../modules/role-assignment-keyvault.bicep' = {\n  name: 'grant'\n}")]
    public void RoleAssignmentRule_FlagsAGrant(string bicep)
    {
        Assert.NotEmpty(RoleAssignmentViolations(WithoutComments(bicep)));
    }

    [Theory]
    // In an NSG's rule array.
    [InlineData("securityRules: [\n  {\n    name: 'AllowSsh'\n    properties: {\n      priority: 100\n      direction: 'Inbound'\n      access: 'Allow'\n      destinationPortRange: '22'\n    }\n  }\n]")]
    // A child resource, direction after access.
    [InlineData("resource r 'Microsoft.Network/networkSecurityGroups/securityRules@2024-05-01' = {\n  properties: { access: 'Allow', direction: 'Inbound' }\n}")]
    // Access not written as a literal.
    [InlineData("properties: {\n  direction: 'Inbound'\n  access: ruleAccess\n}")]
    // No direction to read.
    [InlineData("properties: {\n  access: 'Allow'\n}")]
    // A sibling rule that is outbound does not excuse an inbound one.
    [InlineData("[ { properties: { access: 'Allow', direction: 'Outbound' } }\n  { properties: { access: 'Allow', direction: 'Inbound' } } ]")]
    public void InboundRule_FlagsAnInboundAllow(string bicep)
    {
        Assert.NotEmpty(InboundAllowViolations(WithoutComments(bicep)));
    }

    [Theory]
    [InlineData("properties: { direction: 'Inbound', access: 'Allow', protocol: '*', sourceAddressPrefix: '*', destinationPortRange: '*' }")]
    [InlineData("properties: { direction: 'Inbound', access: 'Deny', protocol: 'Tcp', sourceAddressPrefix: '*', destinationPortRange: '22' }")]
    [InlineData("properties: { direction: 'Outbound', access: 'Deny', protocol: '*', sourceAddressPrefix: '*', destinationPortRange: '*' }")]
    [InlineData("// properties: { direction: 'Inbound', access: 'Deny', protocol: '*', sourceAddressPrefix: '*', destinationPortRange: '*' }")]
    public void DenyAllCheck_DoesNotAcceptANarrowerOrMissingRule(string bicep)
    {
        Assert.False(HasDenyAllInbound(WithoutComments(bicep)));
    }

    // ---- must-not-fire control --------------------------------------------------------------------------------

    [Fact]
    public void Rules_AcceptCommentsOutboundAllowAndTheScannedModules()
    {
        var bicep = WithoutComments("""
            // identity: { type: 'SystemAssigned' } and Microsoft.Authorization/roleAssignments are forbidden.
            /* access: 'Allow' */
            @description('See https://example.test/identity')
            param location string
            module runners '../modules/ci-runner-vm.bicep' = { name: 'r' }
            module alerts '../modules/ci-runner-alerts.bicep' = { name: 'a' }
            var rules = [
              { properties: { access: 'Allow', direction: 'Outbound' } }
              { properties: { access: 'Deny', direction: 'Inbound' } }
            ]
            """);

        Assert.Empty(IdentityViolations(bicep));
        Assert.Empty(RoleAssignmentViolations(bicep));
        Assert.Empty(InboundAllowViolations(bicep));
    }

    // ---- rules -----------------------------------------------------------------------------------------------

    private static IEnumerable<string> IdentityViolations(string code) =>
        IdentityProperty.Matches(code).Select(m => $"an identity property at line {LineOfProperty(code, m)}");

    private static IEnumerable<string> RoleAssignmentViolations(string code) =>
        RoleAssignment.Matches(code).Select(m => $"a role assignment at line {SourceScan.LineOf(code, m.Index)}")
            .Concat(ModuleDeclaration.Matches(code)
                .Where(m => !ScannedModuleReferences.Contains(m.Groups["path"].Value))
                .Select(m => $"module '{m.Groups["path"].Value}', which this guard does not scan"));

    /// <summary>Every security rule whose access is not the literal Deny and whose direction is not the literal Outbound.</summary>
    private static IEnumerable<string> InboundAllowViolations(string code) =>
        AccessProperty.Matches(code)
            .Where(m => Value(code, m) != "'Deny'" && !HasValue(EnclosingObject(code, m.Index), "direction", "'Outbound'"))
            .Select(m => $"a security rule that is not Deny or Outbound (access: {Value(code, m)}) at line {LineOfProperty(code, m)}");

    private static bool HasDenyAllInbound(string code) =>
        AccessProperty.Matches(code).Any(m =>
        {
            var rule = EnclosingObject(code, m.Index);
            return Value(code, m) == "'Deny'"
                   && HasValue(rule, "direction", "'Inbound'")
                   && HasValue(rule, "protocol", "'*'")
                   && HasValue(rule, "sourceAddressPrefix", "'*'")
                   && HasValue(rule, "destinationPortRange", "'*'");
        });

    // ---- scanning --------------------------------------------------------------------------------------------

    /// <summary>An object property named <paramref name="name"/>: at the start of a line, or after <c>{</c> or <c>,</c>.</summary>
    private static Regex Property(string name) =>
        new($@"(?:^|[{{,])[ \t]*'?(?<name>{name})'?[ \t]*:[ \t]*", RegexOptions.Compiled | RegexOptions.Multiline);

    private static int LineOfProperty(string code, Match property) => SourceScan.LineOf(code, property.Groups["name"].Index);

    /// <summary>The text of the property's value, up to the end of its line, a comma or a closing brace.</summary>
    private static string Value(string code, Match property) =>
        Regex.Match(code[(property.Index + property.Length)..], @"\A[^\r\n,}]*").Value.Trim();

    private static bool HasValue(string code, string name, string value) =>
        Property(name).Matches(code).Any(m => Value(code, m) == value);

    /// <summary>The innermost <c>{ … }</c> around <paramref name="index"/>; braces inside strings are ignored.</summary>
    private static string EnclosingObject(string code, int index)
    {
        var shape = StringOrComment.Replace(code, m => new string('_', m.Length));
        var open = index;
        for (var depth = 0; open >= 0; open--)
        {
            if (shape[open] == '}' && open != index)
            {
                depth++;
            }
            else if (shape[open] == '{' && depth-- == 0)
            {
                break;
            }
        }

        if (open < 0)
        {
            return string.Empty;
        }

        var close = open;
        for (var depth = 0; close < shape.Length - 1; close++)
        {
            if (shape[close] == '{')
            {
                depth++;
            }
            else if (shape[close] == '}' && --depth == 0)
            {
                break;
            }
        }

        return code[open..(close + 1)];
    }

    private static string WithoutComments(string bicep) =>
        StringOrComment.Replace(bicep.ReplaceLineEndings("\n"), m => m.Groups["string"].Value);

    private static string Read(string relativePath) =>
        WithoutComments(File.ReadAllText(Path.Combine(SourceScan.RepoRoot, relativePath)));

    private static void AssertNoViolations(Func<string, IEnumerable<string>> rule)
    {
        var violations = RunnerTemplates.SelectMany(path => rule(Read(path)).Select(v => $"{path}: {v}")).ToList();

        Assert.True(violations.Count == 0, "A CI runner holds no Azure identity and accepts no inbound traffic (NFR-04): " + string.Join("; ", violations));
    }
}
