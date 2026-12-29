using System.Text.Json;
using Azure.Core;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse.FetchXml;
using Sprk.Bff.Api.Services.Dataverse.Models;
using Sprk.Bff.Api.Tests.Api.ExternalAccess;
using Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// #4817: a principal that composed fewer than all three root types refuses to answer for the others, every module's
/// statement matches what its scope reads, and a module read over the narrower principal answers as over the full one.
/// The routes themselves are covered by <c>ExternalRootTypesReadTests</c>.
/// </summary>
[Trait("category", "external-access")]
public sealed class Issue4817_ComposedRootTypesTests
{
    private static readonly Guid Contact = Guid.Parse("a4817100-0000-4000-8000-0000000000c1");
    private static readonly Guid LinkedContact = Guid.Parse("a4817100-0000-4000-8000-0000000000c2");
    private static readonly Guid SystemUser = Guid.Parse("a4817100-0000-4000-8000-000000000051");
    private static readonly Guid Held = Guid.Parse("a4817100-0000-4000-8000-0000000000a1");
    private static readonly Guid NotHeld = Guid.Parse("a4817100-0000-4000-8000-0000000000a2");
    private static readonly Guid Invoice = Guid.Parse("a4817100-0000-4000-8000-0000000000e1");

    private static readonly ExternalGrantRootType[] Types = Enum.GetValues<ExternalGrantRootType>();

    private static CallerPrincipal Composed(params ExternalGrantRootType[] types) => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = Contact,
        SystemUserId = SystemUser,
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
        ComposedRootTypes = types.ToHashSet(),
    };

    // ── the principal ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Every read of one root type's access.</summary>
    private static readonly (string Name, ExternalGrantRootType Type, Func<CallerPrincipal, object?> Read)[] TypedReads =
    {
        ("ProjectAccess", ExternalGrantRootType.Project, p => p.ProjectAccess),
        ("ReadableProjects", ExternalGrantRootType.Project, p => p.ReadableProjects),
        ("GetAccessibleProjectIds", ExternalGrantRootType.Project, p => p.GetAccessibleProjectIds()),
        ("HasProjectAccess", ExternalGrantRootType.Project, p => p.HasProjectAccess(Held)),
        ("GetAccessLevel", ExternalGrantRootType.Project, p => p.GetAccessLevel(Held)),
        ("GetEffectiveRights", ExternalGrantRootType.Project, p => p.GetEffectiveRights(Held)),
        ("RightsOn project", ExternalGrantRootType.Project, p => p.RightsOn(ExternalGrantRootType.Project, Held)),
        ("IsRootSetTruncated project", ExternalGrantRootType.Project, p => p.IsRootSetTruncated(ExternalGrantRootType.Project)),
        ("MatterAccess", ExternalGrantRootType.Matter, p => p.MatterAccess),
        ("AccessibleMatterIds", ExternalGrantRootType.Matter, p => p.AccessibleMatterIds),
        ("GetAccessibleMatterIds", ExternalGrantRootType.Matter, p => p.GetAccessibleMatterIds()),
        ("GetMatterRights", ExternalGrantRootType.Matter, p => p.GetMatterRights(Held)),
        ("RightsOn matter", ExternalGrantRootType.Matter, p => p.RightsOn(ExternalGrantRootType.Matter, Held)),
        ("IsRootSetTruncated matter", ExternalGrantRootType.Matter, p => p.IsRootSetTruncated(ExternalGrantRootType.Matter)),
        ("WorkAssignmentAccess", ExternalGrantRootType.WorkAssignment, p => p.WorkAssignmentAccess),
        ("AccessibleWorkAssignmentIds", ExternalGrantRootType.WorkAssignment, p => p.AccessibleWorkAssignmentIds),
        ("GetAccessibleWorkAssignmentIds", ExternalGrantRootType.WorkAssignment, p => p.GetAccessibleWorkAssignmentIds()),
        ("GetWorkAssignmentRights", ExternalGrantRootType.WorkAssignment, p => p.GetWorkAssignmentRights(Held)),
        ("RightsOn work assignment", ExternalGrantRootType.WorkAssignment, p => p.RightsOn(ExternalGrantRootType.WorkAssignment, Held)),
        ("IsRootSetTruncated work assignment", ExternalGrantRootType.WorkAssignment, p => p.IsRootSetTruncated(ExternalGrantRootType.WorkAssignment)),
    };

    public static TheoryData<string> TypedReadNames => new(TypedReads.Select(r => r.Name));

    [Theory]
    [MemberData(nameof(TypedReadNames))]
    public void ReadingOneRootType_ThrowsUnlessThatTypeWasComposed(string name)
    {
        var (_, type, read) = TypedReads.Single(r => r.Name == name);

        FluentActions.Invoking(() => read(Composed(type))).Should().NotThrow("its own type was composed");
        FluentActions.Invoking(() => read(Composed(Types.Where(t => t != type).ToArray()))).Should().Throw<RootTypeNotComposedException>();
        FluentActions.Invoking(() => read(Composed())).Should().Throw<RootTypeNotComposedException>();
    }

    private static readonly (string Name, Func<CallerPrincipal, object?> Read)[] DerivedReads =
    {
        ("LinkedContactGrantsOpenRecords", p => p.LinkedContactGrantsOpenRecords),
        ("ReadableRecordLevels", p => p.ReadableRecordLevels),
        ("UndatedAccessTermEntityTypes", p => p.UndatedAccessTermEntityTypes),
    };

    public static TheoryData<string> DerivedReadNames => new(DerivedReads.Select(r => r.Name));

    [Theory]
    [MemberData(nameof(DerivedReadNames))]
    public void AnAnswerDerivedFromAllThree_ThrowsWhenAnyIsMissing(string name)
    {
        var read = DerivedReads.Single(r => r.Name == name).Read;

        FluentActions.Invoking(() => read(Composed(Types))).Should().NotThrow();
        FluentActions.Invoking(() => read(Composed())).Should().Throw<RootTypeNotComposedException>();
        foreach (var missing in Types)
            FluentActions.Invoking(() => read(Composed(Types.Where(t => t != missing).ToArray())))
                .Should().Throw<RootTypeNotComposedException>($"{missing} was not composed");
    }

    [Fact]
    public void DataverseConfirmsWrites_NeedsOneComposedType_AndHoldsLinkedContactTermNeedsNone()
    {
        foreach (var type in Types)
            Composed(type).DataverseConfirmsWrites.Should().BeFalse();
        FluentActions.Invoking(() => Composed().DataverseConfirmsWrites).Should().Throw<RootTypeNotComposedException>();

        Composed().HoldsLinkedContactTerm.Should().BeFalse();
        Composed(ExternalGrantRootType.Project).HoldsLinkedContactTerm.Should().BeFalse();
    }

    [Fact]
    public void APrincipalBuiltDirectly_HoldsAllThree()
    {
        var principal = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.CiamContact,
            ContactId = Contact,
            ProjectAccess = Array.Empty<CallerProjectAccess>(),
        };

        principal.ComposedRootTypes.Should().BeEquivalentTo(Types);
        foreach (var (_, _, read) in TypedReads)
            FluentActions.Invoking(() => read(principal)).Should().NotThrow();
    }

    [Fact]
    public void TheException_IsNoneOfTheTypesHandlersMapToAnAnswer()
    {
        // Handlers answer InvalidOperationException and ArgumentException as 404 and 400.
        typeof(RootTypeNotComposedException).BaseType.Should().Be(typeof(Exception));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, null)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public void TheRecordTabs_OfALicensedUser_AreNoOnlyWhenThereIsNoLinkToAsk(bool composed, bool separateLink, bool? expected)
    {
        var principal = new CallerPrincipal
        {
            Plane = CallerPrincipalPlane.Workforce,
            ContactId = Contact,
            SystemUserId = SystemUser,
            ProjectAccess = Array.Empty<CallerProjectAccess>(),
            ComposedRootTypes = composed ? ExternalRootTypes.All : ExternalRootTypes.None,
            HasSeparateLinkedHomeContact = separateLink,
            LinkedContactGrantsOpenRecords = composed && separateLink,
        };

        var ask = () => ModuleEntitlementResolver.IsGrantedWorkforceContact(principal);

        if (expected is null)
            ask.Should().Throw<RootTypeNotComposedException>("the linked contact's grants were not composed: unknown, not no");
        else
            ask().Should().Be(expected.Value);
    }

    // ── the composition ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The evaluator double: <see cref="Held"/> readable in every type, <see cref="NotHeld"/> with no right.</summary>
    private static IAccessibleRecordSetService Sets(bool empty = false, ExternalGrantRootType? capped = null, List<string>? started = null)
    {
        AccessibleRecordSet Set(string entity)
        {
            started?.Add(entity);
            return new AccessibleRecordSet
            {
                PrincipalKind = WorkforcePrincipalKind.SystemUser,
                EntityType = entity,
                Rights = empty
                    ? new Dictionary<Guid, AccessRights>()
                    : new Dictionary<Guid, AccessRights> { [Held] = AccessRights.Read | AccessRights.Write, [NotHeld] = AccessRights.None },
                Sources = new AccessibleRecordSetSources(true, true, false),
                Capped = capped is { } type && ExternalGrantRoot.LogicalNameFor(type) == entity,
            };
        }

        var sets = new Mock<IAccessibleRecordSetService>(MockBehavior.Strict);
        sets.Setup(s => s.ComposeAsync(It.IsAny<WorkforcePrincipal>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((WorkforcePrincipal _, string entity, CancellationToken _) => Set(entity));
        sets.Setup(s => s.ComposeForCiamContactAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, string entity, CancellationToken _) => Set(entity));
        return sets.Object;
    }

    private static WorkforcePrincipal Workforce(string caller) => (caller == "contact"
        ? WorkforcePrincipalResolution.ForContact(Contact, "oid", "tid")
        : WorkforcePrincipalResolution.ForSystemUser(SystemUser, Contact, "oid", "tid")).Principal!;

    private static async Task<CallerPrincipal> ComposeAsync(
        string caller, IAccessibleRecordSetService sets, IReadOnlySet<ExternalGrantRootType>? types) =>
        (caller == "partner"
            ? await CiamContactPrincipalStrategy.ComposeAsync(sets, Contact, "p@x.test", "oid", CancellationToken.None, types)
            : await WorkforcePrincipalStrategy.ComposeAsync(sets, Workforce(caller), "p@x.test", CancellationToken.None, types)).Principal;

    [Theory]
    [InlineData("licensed user")]
    [InlineData("contact")]
    [InlineData("partner")]
    public async Task ComposeAsync_WithoutAStatement_ComposesAllThreeInOrder_AndWithOne_OnlyThose(string caller)
    {
        var all = new List<string>();
        (await ComposeAsync(caller, Sets(started: all), types: null)).ComposedRootTypes.Should().BeEquivalentTo(Types);
        all.Should().Equal("sprk_project", "sprk_matter", "sprk_workassignment");

        var some = new List<string>();
        var principal = await ComposeAsync(
            caller, Sets(started: some), ExternalRootTypes.Of(ExternalGrantRootType.WorkAssignment, ExternalGrantRootType.Project));
        some.Should().Equal("sprk_project", "sprk_workassignment");
        principal.ComposedRootTypes.Should().BeEquivalentTo(new[] { ExternalGrantRootType.Project, ExternalGrantRootType.WorkAssignment });
        principal.AccessibleWorkAssignmentIds.Should().Equal(Held);
    }

    [Fact]
    public async Task TheFirstFault_InOrder_IsRethrown_AmongTheTypesComposed()
    {
        var sets = new Mock<IAccessibleRecordSetService>(MockBehavior.Strict);
        sets.Setup(s => s.ComposeForCiamContactAsync(Contact, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (Guid _, string entity, CancellationToken _) =>
            {
                if (entity == "sprk_matter")
                    await Task.Delay(30); // the later type faults first
                throw new TimeoutException(entity);
            });

        var act = () => ComposeAsync(
            "partner", sets.Object, ExternalRootTypes.Of(ExternalGrantRootType.Matter, ExternalGrantRootType.WorkAssignment));

        (await act.Should().ThrowAsync<TimeoutException>()).WithMessage("sprk_matter");
        sets.Verify(s => s.ComposeForCiamContactAsync(Contact, "sprk_workassignment", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task TheComposition_RefusesTheSetOfATypeItDidNotCompose()
    {
        var composed = await WorkforcePrincipalStrategy.ComposeAsync(
            Sets(), Workforce("contact"), null, CancellationToken.None, ExternalRootTypes.Of(ExternalGrantRootType.Matter));

        composed.SetFor("sprk_matter").Should().NotBeNull();
        FluentActions.Invoking(() => composed.SetFor("sprk_project")).Should().Throw<RootTypeNotComposedException>();
        FluentActions.Invoking(() => composed.WorkAssignments).Should().Throw<RootTypeNotComposedException>();
        composed.SetFor("sprk_event").Should().BeNull();
    }

    // ── the modules' statements ──────────────────────────────────────────────────────────────────────────────────────

    private static readonly ExternalModuleRegistry Production = ProductionRegistry();

    private static ExternalModuleRegistry ProductionRegistry()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddExternalAccess();
        return services.BuildServiceProvider().GetRequiredService<ExternalModuleRegistry>();
    }

    [Fact]
    public void TheProductionModules_StateTheReviewedRootTypes()
    {
        Production.Modules.ToDictionary(m => m.RecordEntity, m => string.Join(",", m.RootTypesRead.Order()))
            .Should().BeEquivalentTo(new Dictionary<string, string>
            {
                ["sprk_project"] = "Project",
                ["sprk_matter"] = "Matter",
                ["sprk_workassignment"] = "WorkAssignment",
                ["sprk_servicerequest"] = "",
                ["sprk_gridconfiguration"] = "",
                ["sprk_document"] = "Project,Matter,WorkAssignment",
                ["sprk_invoice"] = "Project,Matter,WorkAssignment",
            });
    }

    /// <summary>Rule 6, for every registered module: its scope reads every type it states, and no other.</summary>
    [Fact]
    public void EveryModulesStatement_IsExactlyWhatItsDimensionsRead()
    {
        Production.Modules.Should().HaveCountGreaterThan(5);
        foreach (var module in Production.Modules)
        {
            var row = new Dictionary<string, object?> { ["@logicalName"] = module.RecordEntity };
            var stated = Composed(module.RootTypesRead.ToArray());
            FluentActions.Invoking(() =>
            {
                module.AccessibleSets(stated);
                module.IsRecordAccessible(stated, Held);
                module.ScopeRows(stated, new[] { row });
            }).Should().NotThrow($"{module.Name} reads no type it does not state");

            foreach (var type in module.RootTypesRead)
                FluentActions.Invoking(() => module.AccessibleSets(Composed(Types.Where(t => t != type).ToArray())))
                    .Should().Throw<RootTypeNotComposedException>($"{module.Name} reads {type}");
        }
    }

    private static ExternalModuleDescriptor Refusable(string condition, IReadOnlySet<ExternalGrantRootType>? stated)
    {
        var (entity, attribute) = condition switch
        {
            "secure roots" => ("sprk_todo", "sprk_regardingworkassignment"),
            "document narrowing" => ("sprk_document", "sprk_workassignment"),
            "invoice rows" => ("sprk_invoice", "sprk_regardingworkassignment"),
            _ => ("sprk_todo", "sprk_regardingservicerequest"),
        };
        return new ExternalModuleDescriptor
        {
            Name = "issue-4817",
            RecordEntity = entity,
            StatedRootTypes = stated,
            RequireReadOnSecureRoots = condition == "secure roots",
            ScopeDimensions = new[]
            {
                new ScopeDimension
                {
                    Attribute = attribute,
                    AccessibleIds = p => p.GetAccessibleWorkAssignmentIds(),
                    Source = condition == "per-request dimension" ? ScopeDimensionSource.CallerServiceRequests : ScopeDimensionSource.Principal,
                },
            },
            PrimaryNameAttribute = "sprk_name",
            ReadableColumns = new HashSet<string> { entity + "id", "sprk_name", attribute },
        };
    }

    [Theory]
    [InlineData("secure roots", "secure roots")]
    [InlineData("document narrowing", "narrows documents")]
    [InlineData("per-request dimension", "per-request")]
    [InlineData("invoice rows", "invoice rows")]
    public void ANarrowStatement_IsRefusedForAModuleWhoseRowsOtherRootsJudge(string condition, string reason)
    {
        var narrow = ExternalRootTypes.Of(ExternalGrantRootType.WorkAssignment);
        FluentActions.Invoking(() => new ExternalModuleRegistry().Register(Refusable(condition, narrow)))
            .Should().Throw<InvalidOperationException>().WithMessage($"*states only*{reason}*");
        FluentActions.Invoking(() => new ExternalModuleRegistry().Register(Refusable(condition, ExternalRootTypes.None)))
            .Should().Throw<InvalidOperationException>().WithMessage($"*states only*{reason}*");

        FluentActions.Invoking(() => new ExternalModuleRegistry().Register(Refusable(condition, null))).Should().NotThrow("no statement");
        FluentActions.Invoking(() => new ExternalModuleRegistry().Register(Refusable(condition, ExternalRootTypes.All))).Should().NotThrow();
    }

    [Fact]
    public void ANarrowStatement_IsAcceptedForAModuleWithNoneOfThoseConditions()
    {
        var registry = new ExternalModuleRegistry();

        registry.Register(Refusable("none", ExternalRootTypes.Of(ExternalGrantRootType.WorkAssignment)));

        registry.FindByEntity("sprk_todo")!.RootTypesRead.Should().BeEquivalentTo(new[] { ExternalGrantRootType.WorkAssignment });
    }

    // ── the same answer as over all three ────────────────────────────────────────────────────────────────────────────

    private static readonly string[] NarrowModules =
        { "sprk_project", "sprk_matter", "sprk_workassignment", "sprk_servicerequest", "sprk_gridconfiguration" };

    public static TheoryData<string, string, string, string> Equivalences()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var entity in NarrowModules)
            foreach (var caller in new[] { "licensed user", "contact", "partner" })
                foreach (var scope in new[] { "records", "empty" })
                    foreach (var capped in Types.Select(t => t.ToString()).Prepend("nothing"))
                        data.Add(entity, caller, scope, capped);
        return data;
    }

    [Theory]
    [MemberData(nameof(Equivalences))]
    public async Task AModuleRead_AnswersAsItDoesOverAllThree(string entity, string caller, string scope, string cappedType)
    {
        var module = Production.FindByEntity(entity)!;
        ExternalGrantRootType? capped = Enum.TryParse<ExternalGrantRootType>(cappedType, out var parsed) ? parsed : null;
        var full = await ComposeAsync(caller, Sets(scope == "empty", capped), types: null);
        var narrow = await ComposeAsync(caller, Sets(scope == "empty", capped), module.RootTypesRead);

        var (fetchedFull, rows) = await FetchAsync(entity, full);
        var (fetchedNarrow, _) = await FetchAsync(entity, narrow);
        fetchedNarrow.Should().Be(fetchedFull);

        foreach (var id in RowIds(entity, full))
            (await RecordAsync(entity, id, narrow)).Should().Be(await RecordAsync(entity, id, full));

        // Not vacuous: the caller's own row is listed, the other never is.
        var expected = entity switch
        {
            "sprk_gridconfiguration" => 1,
            "sprk_servicerequest" => caller == "partner" ? 0 : 1, // the partner switch is off by default
            _ => scope == "empty" ? 0 : 1,
        };
        rows.Entities.Should().HaveCount(expected);

        // Rule 9: a capped set marks the list only when the list is scoped by it (a partner's sets carry no such mark).
        rows.Truncated.Should().Be(caller != "partner" && capped is { } type && module.RootTypesRead.Contains(type));
    }

    private static Guid[] RowIds(string entity, CallerPrincipal principal) => entity == "sprk_gridconfiguration"
        ? new[] { Production.FindByEntity(entity)!.AccessibleSets(principal)[0].Ids.First(), NotHeld }
        : new[] { Held, NotHeld };

    private static async Task<(string Json, FetchResponseDto Response)> FetchAsync(string entity, CallerPrincipal principal)
    {
        var idColumn = entity + "id";
        var requests = entity == "sprk_servicerequest";
        var rows = RowIds(entity, principal).Select((id, i) =>
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["@logicalName"] = entity, [idColumn] = id };
            if (requests)
                row["sprk_requestedby"] = i == 0 ? Contact : LinkedContact;
            return (IReadOnlyDictionary<string, object?>)row;
        }).ToArray();
        var result = await ExternalModuleDataEndpoints.ExecuteScopedFetchCoreAsync(
            Request(entity), principal, Production, new FetchXmlEntityExtractor(),
            (_, _) => Task.FromResult(new FetchResponseDto(rows, MoreRecords: false, PagingCookie: null)),
            NoFlags, NoNarrowing, NullLogger.Instance, CancellationToken.None,
            hideInvoices: (_, ids, _) => Task.FromResult(InvoiceVisibilityResult.NotHidden(ids.ToList())));
        var response = result.Should().BeAssignableTo<IValueHttpResult>().Subject.Value.Should().BeOfType<FetchResponseDto>().Subject;
        return (JsonSerializer.Serialize(response), response);
    }

    private static async Task<string> RecordAsync(string entity, Guid id, CallerPrincipal principal)
    {
        var result = await ExternalModuleDataEndpoints.GetScopedRecordCoreAsync(
            entity, id, select: entity + "id", principal, Production,
            (_, recordId, _, _) => Task.FromResult<IReadOnlyDictionary<string, object?>>(
                new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { [entity + "id"] = recordId }),
            NullLogger.Instance, CancellationToken.None);
        return $"{((IStatusCodeHttpResult)result).StatusCode} {JsonSerializer.Serialize(((IValueHttpResult)result).Value)}";
    }

    private static FetchRequestDto Request(string entity) => new(
        entity,
        $"<fetch><entity name='{entity}'><attribute name='{entity}id'/>"
        + (entity == "sprk_servicerequest" ? "<attribute name='sprk_requestedby'/>" : "") + "</entity></fetch>",
        PagingCookie: null);

    private static readonly NonSecureRootReader NoFlags = (_, _) =>
        Task.FromResult(new NonSecureRootsRead(new HashSet<(ExternalGrantRootType Root, Guid Id)>()));

    private static readonly DocumentNarrower NoNarrowing = (_, rows, ct) =>
        ExternalDocumentNarrowing.DecideAsync(rows, (set, _, _) => throw new InvalidOperationException($"unexpected read of {set}"), ct);

    // ── the invoice predicate itself, over the narrower principal ────────────────────────────────────────────────────

    /// <summary>
    /// The fetch and record pipelines over the REAL invoice predicate and rows that name an invoice. A work assignment is a root, so its link
    /// is shown or blanked (its module here returns the column; the production one does not); a service request is a child, so the row is
    /// shown or hidden. A project or a matter has no link to decide.
    /// </summary>
    [Theory]
    [InlineData("sprk_workassignment", "contact", true)]
    [InlineData("sprk_workassignment", "contact", false)]
    [InlineData("sprk_workassignment", "partner", true)]
    [InlineData("sprk_workassignment", "partner", false)]
    [InlineData("sprk_servicerequest", "contact", true)]
    [InlineData("sprk_servicerequest", "contact", false)]
    [InlineData("sprk_matter", "contact", false)]
    [InlineData("sprk_matter", "partner", false)]
    [InlineData("sprk_project", "contact", false)]
    [InlineData("sprk_project", "partner", false)]
    public async Task ARowThatNamesAnInvoice_IsDecided_AsItIsOverAllThree(string entity, string caller, bool ownFirmsInvoice)
    {
        const string link = "sprk_regardinginvoice";
        var linked = InvoiceLinks.LinkColumnsOf(entity).Count > 0;
        var world = new InvoiceWorld();
        var invoice = world.OwnedInvoice();
        if (!ownFirmsInvoice)
            world.InvoiceFirm(invoice, NotHeld);
        var hiding = InvoiceHidingStub.Real(world);
        var registry = new ExternalModuleRegistry();
        foreach (var module in Production.Modules)
            registry.Register(module.RecordEntity == "sprk_workassignment" ? ExternalRootTypesInvoiceLinkTests.WithInvoiceLink(module) : module);
        IReadOnlyDictionary<string, object?> row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["@logicalName"] = entity,
            [entity + "id"] = Held,
            ["sprk_requestedby"] = Contact,
            [link] = invoice,
        };
        var request = entity == "sprk_workassignment"
            ? Request(entity) with { FetchXml = $"<fetch><entity name='{entity}'><attribute name='{entity}id'/><attribute name='{link}'/></entity></fetch>" }
            : Request(entity);

        async Task<(FetchResponseDto Fetched, string Record)> ReadAsync(IReadOnlySet<ExternalGrantRootType>? types)
        {
            var principal = await ComposeAsync(caller, Sets(), types);
            var fetched = await ExternalModuleDataEndpoints.ExecuteScopedFetchCoreAsync(
                request, principal, registry, new FetchXmlEntityExtractor(),
                (_, _) => Task.FromResult(new FetchResponseDto(new[] { row }, MoreRecords: false, PagingCookie: null)),
                NoFlags, NoNarrowing, NullLogger.Instance, CancellationToken.None, hideInvoices: hiding.Seam);
            var record = await ExternalModuleDataEndpoints.GetScopedRecordCoreAsync(
                entity, Held, select: entity == "sprk_workassignment" ? $"{entity}id,{link}" : $"{entity}id", principal, registry,
                (_, _, _, _) => Task.FromResult(row), NullLogger.Instance, CancellationToken.None, hiding.Seam);
            return (fetched.Should().BeAssignableTo<IValueHttpResult>().Subject.Value.Should().BeOfType<FetchResponseDto>().Subject,
                $"{((IStatusCodeHttpResult)record).StatusCode} {JsonSerializer.Serialize(((IValueHttpResult)record).Value)}");
        }

        var narrow = await ReadAsync(registry.FindByEntity(entity)!.RootTypesRead);
        world.CallerFirmReads.Should().Be(!linked ? 0 : entity == "sprk_workassignment" ? 2 : 1, "the predicate ran wherever there is a link");
        var full = await ReadAsync(types: null);

        JsonSerializer.Serialize(narrow.Fetched).Should().Be(JsonSerializer.Serialize(full.Fetched));
        narrow.Record.Should().Be(full.Record);
        if (entity == "sprk_servicerequest")
        {
            narrow.Fetched.Entities.Should().HaveCount(ownFirmsInvoice ? 1 : 0);
        }
        else
        {
            narrow.Record.Should().StartWith("200 ");
            var returned = narrow.Fetched.Entities.Should().ContainSingle().Subject;
            returned[entity + "id"].Should().Be(Held);
            if (linked)
                returned[link].Should().Be(ownFirmsInvoice ? invoice : null);
        }
    }

    // ── rule 3: every catch-all lets the exception through ───────────────────────────────────────────────────────────

    /// <summary>A reader inside the pipeline that asks the principal for a type this request did not compose.</summary>
    private static readonly ExternalInvoiceHiding ReadsProjects = (caller, ids, ct) =>
    {
        _ = caller.GetAccessibleProjectIds();
        return Task.FromResult(InvoiceVisibilityResult.NotHidden(ids.ToList()));
    };

    [Fact]
    public async Task TheModuleFetch_LetsItThrough_FromTheInvoiceLinkOfARoot()
    {
        var link = InvoiceLinks.LinkColumnsOf("sprk_workassignment").First();
        var principal = await ComposeAsync("licensed user", Sets(), ExternalRootTypes.Of(ExternalGrantRootType.WorkAssignment));

        var redact = () => ExternalModuleDataEndpoints.RedactRootInvoiceLinksAsync(
            "sprk_workassignment", new[] { (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?> { [link] = Invoice } },
            principal, ReadsProjects, NullLogger.Instance, CancellationToken.None);

        await redact.Should().ThrowAsync<RootTypeNotComposedException>();
    }

    [Fact]
    public async Task TheModuleFetch_LetsItThrough_FromInsideTheRead()
    {
        var principal = await ComposeAsync("licensed user", Sets(), ExternalRootTypes.Of(ExternalGrantRootType.Matter));

        var fetch = () => ExternalModuleDataEndpoints.ExecuteScopedFetchCoreAsync(
            Request("sprk_matter"), principal, Production, new FetchXmlEntityExtractor(),
            (_, _) =>
            {
                _ = principal.ProjectAccess;
                throw new InvalidOperationException("not reached");
            },
            NoFlags, NoNarrowing, NullLogger.Instance, CancellationToken.None);

        await fetch.Should().ThrowAsync<RootTypeNotComposedException>();
    }

    [Fact]
    public async Task TheModuleRecordRead_LetsItThrough_FromInsideTheRead()
    {
        var principal = await ComposeAsync("licensed user", Sets(), ExternalRootTypes.Of(ExternalGrantRootType.Matter));

        var read = () => ExternalModuleDataEndpoints.GetScopedRecordCoreAsync(
            "sprk_matter", Held, "sprk_matterid", principal, Production,
            (_, _, _, _) =>
            {
                _ = principal.WorkAssignmentAccess;
                throw new InvalidOperationException("not reached");
            },
            NullLogger.Instance, CancellationToken.None);

        await read.Should().ThrowAsync<RootTypeNotComposedException>();
    }

    [Fact]
    public async Task TheModuleFetch_LetsItThrough_FromAPerRequestDimension()
    {
        var registry = new ExternalModuleRegistry();
        registry.Register(Refusable("per-request dimension", stated: null));

        var fetch = () => ExternalModuleDataEndpoints.ExecuteScopedFetchCoreAsync(
            new FetchRequestDto("sprk_todo", "<fetch><entity name='sprk_todo'><attribute name='sprk_todoid'/></entity></fetch>", null),
            Composed(ExternalGrantRootType.Matter), registry, new FetchXmlEntityExtractor(),
            (_, _) => throw new InvalidOperationException("not reached"),
            NoFlags, NoNarrowing, NullLogger.Instance, CancellationToken.None,
            resolvePerRequestScope: (_, caller, _) =>
                Task.FromResult(new PerRequestScopeIds(caller.GetAccessibleProjectIds().ToHashSet(), Truncated: false)));

        // The resolver's own read, not a later one of the pipeline.
        (await fetch.Should().ThrowAsync<RootTypeNotComposedException>()).Which.Member.Should().Be(nameof(CallerPrincipal.ProjectAccess));
    }

    [Fact]
    public async Task TheInvoiceLinkedRows_LetItThrough()
    {
        var hide = () => ExternalDataService.HideInvoiceLinkedRowsAsync(
            Composed(), new[] { 1 }, _ => new[] { Invoice }, ReadsProjects, NullLogger.Instance, "test", CancellationToken.None);

        await hide.Should().ThrowAsync<RootTypeNotComposedException>();
    }

    [Fact]
    public async Task TheInvoicePredicate_LetsItThrough()
    {
        var service = new ExternalDataService(
            new HttpClient(), new ConfigurationBuilder().Build(), Mock.Of<TokenCredential>(), NullLogger<ExternalDataService>.Instance);
        var partner = await ComposeAsync("partner", Sets(), ExternalRootTypes.None);

        var hide = () => service.HideInvoicesForAsync(
            partner, new[] { Invoice },
            (_, _, _) => throw new InvalidOperationException("not reached"),
            (caller, ct) =>
            {
                _ = caller.MatterAccess;
                throw new InvalidOperationException("not reached");
            });

        await hide.Should().ThrowAsync<RootTypeNotComposedException>();
    }
}
