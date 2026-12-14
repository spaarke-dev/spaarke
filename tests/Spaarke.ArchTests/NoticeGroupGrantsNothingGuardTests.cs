using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 407c (owner decision 2026-12-13; uac-r2 required design, round 2 item 9 amended, Path B): a NOTICE GROUP is a
/// Dataverse team that GRANTS NOTHING. It holds no security role and owns no row, and nothing the product ships gives it either. The
/// delivery-time check (<c>NoticeGroups.ResolveAsync</c>: an Access team, not default, not system-managed, not a uac-r2 security team, no
/// role) and the environment check (<c>scripts/Test-NoticeGroups.ps1 -Verify</c>: zero roles, zero owned rows, zero shares) cover a live
/// team; this guard covers the repository.
/// </summary>
/// <remarks>
/// <para><b>What fails.</b></para>
/// <list type="number">
/// <item>A notice group type (<c>NoticeGroups</c>, <c>NoticeGroupSettings</c>, <c>NoticeGroupResolution</c>, <c>NoticeGroupMember</c>)
/// named in code (not a comment) outside <see cref="AllowedFiles"/>: a notice group's team id can only be reached through them, so no
/// other code can make a notice group an owner, a share target or a role holder.</item>
/// <item>In <see cref="AllowedFiles"/>: an owner or team write (<c>"ownerid"</c>, <c>"owningteam"</c>, <c>@odata.bind</c>, an
/// <c>EntityReference</c> to a team, a <c>Create/Update/Upsert/Delete…</c> call naming the team tables, an Assign, Associate,
/// Disassociate, GrantAccess, ModifyAccess, AddMembersTeam or RemoveMembersTeam request).</item>
/// <item>A SpaarkeMaster (or any) solution file that declares a team, a team template or a team-role association: a team is not a
/// solution component, so a role is never shipped to a notice group.</item>
/// <item>A shipped settings body (<c>content/docketing/settings/**</c>, the file every environment is seeded from) that carries a
/// <c>noticeGroups</c> section (uac-r2 407c pass 1 F4a): a team id is an environment's own, set by its administrator through the settings
/// service and checked by <c>-Verify</c> there; the product never ships one.</item>
/// </list>
/// <para><b>Limits.</b> A name match: code that reaches a team id by another path (a computed table name, a raw Web API string built from
/// other constants) is not seen. Enforced by: this guard (ArchTests in CI and the Stop hook).</para>
/// </remarks>
public class NoticeGroupGrantsNothingGuardTests
{
    private static readonly string BffRoot = Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api");

    private static readonly string[] NoticeGroupTypes = ["NoticeGroups", "NoticeGroupSettings", "NoticeGroupResolution", "NoticeGroupMember"];

    /// <summary>The files that may name a notice group type: the Notify outcome folder, the settings snapshot and its loader, and the settings
    /// validator and service (the save-time team check, owner decision 2026-12-13: reads only, so the write scan below covers them too).</summary>
    private static readonly string[] AllowedFiles =
    [
        "src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Notify/",
        "src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Core/GatePolicy.cs",
        "src/server/api/Sprk.Bff.Api/Services/Rules/Admin/DocketingRunSettingsLoader.cs",
        "src/server/api/Sprk.Bff.Api/Services/Rules/Admin/DocketingSettingsValidator.cs",
        "src/server/api/Sprk.Bff.Api/Services/Rules/Admin/DocketingSettingsService.cs",
    ];

    private static readonly HashSet<string> TeamTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "team", "teams", "teamroles", "teammembership", "teammemberships", "teamroles_association", "teammembership_association",
        "TeamEntity", "TeamRolesEntity", "TeamMembershipEntity",
    };

    private static readonly string[] WriteVerbs = ["Create", "Update", "Upsert", "Delete", "Post", "Patch", "Put", "Associate", "Disassociate"];

    private static readonly string[] GrantingRequests =
    [
        "AssignRequest", "AssociateRequest", "DisassociateRequest", "GrantAccessRequest", "ModifyAccessRequest", "AddMembersTeamRequest",
        "RemoveMembersTeamRequest", "AddUserToRecordTeamRequest", "ReassignObjectsOwnerRequest", "ConvertOwnerTeamToAccessTeamRequest",
    ];

    private static readonly Regex SolutionTeamDeclaration = new(@"<\s*(Team|TeamTemplate|teamroles|TeamRoles)\b|teamroles_association", RegexOptions.Compiled);


    private static IEnumerable<(string Path, string Source)> BffFiles() =>
        Directory.EnumerateFiles(BffRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Rel(f), File.ReadAllText(f)));

    private static string Rel(string file) => Path.GetRelativePath(SourceScan.RepoRoot, file).Replace('\\', '/');

    private static bool IsAllowed(string path) => AllowedFiles.Any(a => a.EndsWith('/') ? path.StartsWith(a, StringComparison.Ordinal) : path == a);

    [Fact(DisplayName = "407c: a notice group type is named only in the Notify folder, the settings snapshot and its loader")]
    public void NoticeGroupTypes_AreNamedOnlyInTheAllowedFiles()
    {
        var files = BffFiles().ToList();
        Assert.Contains(files, f => f.Path.EndsWith("Outcomes/Notify/NoticeGroups.cs", StringComparison.Ordinal));
        var problems = files.Where(f => !IsAllowed(f.Path)).SelectMany(f => NamesANoticeGroupType(f.Path, f.Source)).ToList();
        Assert.True(problems.Count == 0,
            "A notice group grants nothing (task 407c, uac-r2 round 2 item 9 amended): only the Notify outcome reads it. Code elsewhere that "
            + "names a notice group type could make the team an owner, a share target or a role holder:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "407c: the files that read notice groups write no owner, no share, no team, no membership and no role")]
    public void TheNoticeGroupFiles_WriteNoOwnerOrTeam()
    {
        var files = BffFiles().Where(f => IsAllowed(f.Path)).ToList();
        Assert.True(files.Count >= 4, "the allowed files were not found");
        var problems = files.SelectMany(f => GrantingWrites(f.Path, f.Source)).ToList();
        Assert.True(problems.Count == 0,
            "The notice group files may only READ the team (task 407c). The outbox row's owner is the member's systemuser, written by "
            + "OutboxService:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "407c: the outbox row's owner is a systemuser (a notice is never owned by a team)")]
    public void TheOutboxOwner_IsASystemUser()
    {
        var outbox = File.ReadAllText(Path.Combine(BffRoot, "Services", "Notifications", "OutboxService.cs"));
        Assert.Matches(@"\[OwnerColumn\]\s*=\s*new EntityReference\(""systemuser"",", outbox);
        Assert.DoesNotMatch(@"\[OwnerColumn\]\s*=\s*new EntityReference\(""team""", outbox);
    }

    [Fact(DisplayName = "407c: no solution file declares a team, a team template or a team-role association")]
    public void NoSolution_DeclaresATeamRole()
    {
        var root = Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions");
        var files = Directory.EnumerateFiles(root, "*.xml", SearchOption.AllDirectories).ToList();
        Assert.NotEmpty(files);
        var problems = files.Where(f => SolutionTeamDeclaration.IsMatch(File.ReadAllText(f))).Select(Rel).ToList();
        Assert.True(problems.Count == 0,
            "A team is not a solution component; a solution that declares one (or a team-role association) could ship a role to a notice "
            + "group (task 407c):\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "407c: no shipped settings body carries a noticeGroups section (a notice group team is an environment's own, never shipped)")]
    public void NoShippedSettings_CarryNoticeGroups()
    {
        var settingsRoot = Path.Combine(SourceScan.RepoRoot, "content", "docketing", "settings");
        var files = Directory.EnumerateFiles(settingsRoot, "*.json", SearchOption.AllDirectories).ToList();
        Assert.Contains(files, f => Path.GetFileName(f) == "default-settings.json");

        // The settings the BFF and the provisioning seeder embed are these files (so this scan covers what ships).
        foreach (var project in new[] { "src/server/api/Sprk.Bff.Api/Sprk.Bff.Api.csproj", "src/server/services/Sprk.Provisioning.ControlPlane.Core/Sprk.Provisioning.ControlPlane.Core.csproj" })
        {
            var text = File.ReadAllText(Path.Combine(SourceScan.RepoRoot, project));
            Assert.Contains(@"content\docketing\settings\default-settings.json", text, StringComparison.Ordinal);
        }

        var problems = files.Where(f => HasNoticeGroups(File.ReadAllText(f))).Select(Rel).ToList();
        Assert.True(problems.Count == 0,
            "A shipped settings body names notice groups (task 407c, uac-r2 pass 1 F4a). A team id is the environment's own: its administrator "
            + "sets it through the settings service and runs scripts/Test-NoticeGroups.ps1 -Verify there:\n  " + string.Join("\n  ", problems));
    }

    // ── Controls ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "407c guard (must fire): each owner, share, team, membership and role write shape in a notice group file")]
    public void GrantingWrites_MustFire()
    {
        string[] shapes =
        [
            "row[\"ownerid\"] = new EntityReference(\"team\", teamId);",
            "var f = new Dictionary<string, object?> { [\"owningteam\"] = teamId };",
            "var body = $\"{{\\\"ownerid@odata.bind\\\":\\\"/teams({teamId})\\\"}}\";",
            "var target = new EntityReference(\"team\", teamId);",
            "var target = new EntityReference(NoticeGroups.TeamEntity, teamId);",
            "await _dataverse.CreateAsync(\"teamroles\", fields, ct);",
            "await _dataverse.UpdateAsync(NoticeGroups.TeamEntity, teamId, fields, ct);",
            "await _dataverse.AssociateAsync(\"team\", teamId, rel, refs, ct);",
            "await _org.ExecuteAsync(new AssignRequest { Assignee = a, Target = t }, ct);",
            "await _org.ExecuteAsync(new GrantAccessRequest { PrincipalAccess = p, Target = t }, ct);",
            "await _org.ExecuteAsync(new AddMembersTeamRequest { TeamId = teamId, MemberIds = ids }, ct);",
            "await _org.ExecuteAsync(new AssociateRequest { Target = t, RelatedEntities = r, Relationship = new(\"teamroles_association\") }, ct);",
        ];
        foreach (var shape in shapes)
            Assert.True(GrantingWrites("fixture.cs", Method(shape)).Count > 0, $"not seen: {shape}");
    }

    [Fact(DisplayName = "407c guard (must not fire): the reads NoticeGroups makes, and comments")]
    public void GrantingWrites_MustNotFire()
    {
        string[] shapes =
        [
            "var q = new QueryExpression(TeamEntity) { ColumnSet = new ColumnSet(\"teamid\", \"teamtype\") };",
            "var q = new QueryExpression(\"teamroles\") { TopCount = 1 }; q.Criteria.AddCondition(\"teamid\", ConditionOperator.Equal, id);",
            "var link = q.AddLink(TeamMembershipEntity, \"systemuserid\", \"systemuserid\", JoinOperator.Inner);",
            "var rows = await _dataverse.RetrieveMultipleAsync(q, ct);",
            "await _outbox.WriteAsync(user, NotificationKind.RulesNotice, envelope, rowId: rowId, cancellationToken: ct);",
            "// never [\"ownerid\"] = new EntityReference(\"team\", id); and no AssignRequest",
        ];
        foreach (var shape in shapes)
            Assert.True(GrantingWrites("fixture.cs", Method(shape)).Count == 0, $"seen but harmless: {shape}");
    }

    [Fact(DisplayName = "407c guard (must fire / must not fire): naming a notice group type in code, not in a comment")]
    public void NoticeGroupNames_Controls()
    {
        Assert.NotEmpty(NamesANoticeGroupType("fixture.cs", Method("var team = settings.NoticeGroups.TeamByRole[\"ANNUITY_TEAM\"];")));
        Assert.NotEmpty(NamesANoticeGroupType("fixture.cs", Method("NoticeGroupSettings groups = NoticeGroupSettings.None;")));
        Assert.NotEmpty(NamesANoticeGroupType("fixture.cs", Method("var r = await NoticeGroups.ResolveAsync(d, c, id, ct);")));
        Assert.Empty(NamesANoticeGroupType("fixture.cs", Method("// NoticeGroups.ResolveAsync is the only reader")));
        Assert.Empty(NamesANoticeGroupType("fixture.cs", Method("var s = \"NoticeGroups\";")));
    }

    [Fact(DisplayName = "407c guard (must fire / must not fire): a solution team declaration, and a shipped noticeGroups section")]
    public void SolutionAndSettings_Controls()
    {
        Assert.Matches(SolutionTeamDeclaration, "<Team Name=\"Annuity Notices\"><TeamRoles><Role id=\"x\"/></TeamRoles></Team>");
        Assert.Matches(SolutionTeamDeclaration, "<TeamTemplate TeamTemplateName=\"x\" />");
        Assert.Matches(SolutionTeamDeclaration, "<relationship name=\"teamroles_association\" />");
        Assert.DoesNotMatch(SolutionTeamDeclaration, "<RolePrivilege name=\"prvReadTeam\" level=\"Global\" />");
        Assert.DoesNotMatch(SolutionTeamDeclaration, "<attribute PhysicalName=\"OwningTeam\">");

        Assert.True(HasNoticeGroups("""{ "noticeGroups": { "groups": [ { "role": "ANNUITY_TEAM", "teamId": "4070c000-0000-4000-8000-0000000000a1" } ] } }"""));
        Assert.True(HasNoticeGroups("""{ "schemaVersion": "1.0", "noticeGroups": { "groups": [] } }"""), "an empty section is still a shipped section");
        Assert.True(HasNoticeGroups("""{ "noticeGroups": null }"""));
        Assert.False(HasNoticeGroups("""{ "profile": "Standard", "taskAssignment": { "byTaskType": [] } }"""));
        Assert.False(HasNoticeGroups("""{ "profile": "Standard", "notes": "noticeGroups are set per environment" }"""), "a mention in a value is not a section");
    }

    // ── The scans ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static string Method(string body) => "class Fixture { async Task M() { " + body + " } }";

    internal static List<string> NamesANoticeGroupType(string path, string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        return root.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(n => NoticeGroupTypes.Contains(n.Identifier.ValueText, StringComparer.Ordinal))
            .Select(n => $"{path}:{n.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: names {n.Identifier.ValueText}")
            .Concat(root.DescendantNodes().OfType<TypeDeclarationSyntax>()
                .Where(t => NoticeGroupTypes.Contains(t.Identifier.ValueText, StringComparer.Ordinal) && !IsAllowed(path) && path != "fixture.cs")
                .Select(t => $"{path}: declares {t.Identifier.ValueText}"))
            .ToList();
    }

    internal static List<string> GrantingWrites(string path, string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var problems = new List<string>();
        string At(SyntaxNode n) => $"{path}:{n.GetLocation().GetLineSpan().StartLinePosition.Line + 1}";

        foreach (var literal in root.DescendantNodes().OfType<LiteralExpressionSyntax>().Where(l => l.IsKind(SyntaxKind.StringLiteralExpression)))
        {
            var text = literal.Token.ValueText;
            if (text is "ownerid" or "owningteam" || text.Contains("@odata.bind", StringComparison.Ordinal))
                problems.Add($"{At(literal)}: owner or bind literal \"{text}\"");
        }

        foreach (var text in root.DescendantNodes().OfType<InterpolatedStringExpressionSyntax>())
        {
            if (text.ToString().Contains("@odata.bind", StringComparison.Ordinal) || text.ToString().Contains("ownerid", StringComparison.Ordinal))
                problems.Add($"{At(text)}: owner or bind string");
        }

        foreach (var creation in root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
        {
            var type = creation is ObjectCreationExpressionSyntax named ? Last(named.Type.ToString()) : null;
            if (type is not null && GrantingRequests.Contains(type, StringComparer.Ordinal))
                problems.Add($"{At(creation)}: {type}");
            if (type == "EntityReference" && creation.ArgumentList?.Arguments.FirstOrDefault() is { } first && NamesTeamTable(first.Expression))
                problems.Add($"{At(creation)}: an EntityReference to a team");
        }

        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = call.Expression switch
            {
                MemberAccessExpressionSyntax m => m.Name.Identifier.ValueText,
                IdentifierNameSyntax i => i.Identifier.ValueText,
                _ => null,
            };
            if (name is null || !WriteVerbs.Any(v => name.StartsWith(v, StringComparison.Ordinal)))
                continue;
            if (call.ArgumentList.Arguments.Any(a => NamesTeamTable(a.Expression)))
                problems.Add($"{At(call)}: {name} on a team table");
        }

        return problems;
    }

    private static bool NamesTeamTable(ExpressionSyntax expression) => expression switch
    {
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) => TeamTables.Contains(literal.Token.ValueText),
        IdentifierNameSyntax identifier => TeamTables.Contains(identifier.Identifier.ValueText),
        MemberAccessExpressionSyntax member => TeamTables.Contains(member.Name.Identifier.ValueText),
        _ => false,
    };

    private static string Last(string typeName) => typeName.Split('.').Last();

    internal static bool HasNoticeGroups(string json) => JsonNode.Parse(json) is JsonObject body && body.ContainsKey("noticeGroups");
}
