using System.Reflection;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Infrastructure.DI;

/// <summary>
/// spaarkeai-word-add-in-r1 task 158 round 5c (item 6b): the two email-document create paths hand THE create-time helper
/// (<see cref="EmailDocumentFilingMirror.CreateFiling"/>) uac-r2's per-child sharee mirror (<see cref="SecureChildShareSynchronizer"/>)
/// resolved from a scope of the REAL host composition (<see cref="CustomWebAppFactory"/>, which replaces only the network-bound
/// services), with scope validation ON. Without it a document created filed under a secure communication would be shared with
/// that record's people only at the two-minute reconcile (the helper logs a Warning then; it no longer skips silently).
/// </summary>
/// <remarks>The send path (<see cref="CommunicationService"/>, a singleton) opens a scope from the factory it holds for each
/// create; the inbound path (<see cref="IncomingCommunicationProcessor"/>, a singleton) creates in a scope of its own factory, and
/// also resolves the shared new-document Access Permission decision (<see cref="CoreAncestorResolver"/>) there. These pin the
/// HOST's registration only. That each call site hands what its scope serves to the helper (a document created filed under a
/// secure email is shared at once) is pinned by behaviour tests (round 5d item 4):
/// <c>OutboundAttachmentArchiveTests.ResolvedSendToASecureMatter_ItsDocumentsCreatedFiled_AreSharedAtOnceWithTheSecureRecordsPeople_ThroughTheScopesSynchronizer</c>
/// and <c>InboundEmailDocumentCreateFilingTests.Item4_ASecureInboundEmail_ItsDocumentsCreatedFiled_AreSharedAtOnceWithTheSecureRecordsPeople_ThroughTheScopesSynchronizer</c>.</remarks>
public sealed class EmailDocumentCreateShareeMirrorRegistrationTests : IClassFixture<CustomWebAppFactory>
{
    private readonly CustomWebAppFactory _factory;

    public EmailDocumentCreateShareeMirrorRegistrationTests(CustomWebAppFactory factory) => _factory = factory;

    [Fact]
    public void MustFire_TheSendPath_HoldsTheHostsScopeFactory_WhoseScopeResolvesTheShareeMirror()
    {
        using var validating = Validating();

        var service = validating.Services.GetRequiredService<CommunicationService>();
        var scopes = ScopeFactoryOf(service);

        scopes.Should().NotBeNull("CommunicationService.CreateEmailDocumentAsync opens its scope from this factory");
        using var scope = scopes!.CreateScope();
        scope.ServiceProvider.GetService<SecureChildShareSynchronizer>().Should().BeOfType<SecureChildShareSynchronizer>(
            "the send path's create-time helper is handed the production synchronizer from this scope (absent: the sharee mirror is skipped)");
    }

    [Fact]
    public void MustFire_TheInboundPath_HoldsTheHostsScopeFactory_WhoseScopeResolvesTheShareeMirrorAndTheAccessDecision()
    {
        using var validating = Validating();

        var processor = validating.Services.GetRequiredService<IncomingCommunicationProcessor>();
        var scopes = ScopeFactoryOf(processor);

        scopes.Should().NotBeNull("IncomingCommunicationProcessor creates its documents in a scope of this factory");
        using var scope = scopes!.CreateScope();
        scope.ServiceProvider.GetService<SecureChildShareSynchronizer>().Should().BeOfType<SecureChildShareSynchronizer>(
            "the inbound create-time helper is handed the production synchronizer from this scope (absent: the sharee mirror is skipped)");
        scope.ServiceProvider.GetService<CoreAncestorResolver>().Should().BeOfType<CoreAncestorResolver>(
            "the inbound create-time helper requires the shared new-document Access Permission decision from this scope");
    }

    private static IServiceScopeFactory? ScopeFactoryOf(object writer) => (IServiceScopeFactory?)writer.GetType()
        .GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
        .Single(f => f.FieldType == typeof(IServiceScopeFactory))
        .GetValue(writer);

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Validating() =>
        _factory.WithWebHostBuilder(builder => builder.UseDefaultServiceProvider(options => options.ValidateScopes = true));
}
