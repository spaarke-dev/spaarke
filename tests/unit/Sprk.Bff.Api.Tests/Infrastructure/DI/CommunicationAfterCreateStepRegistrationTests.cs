using System.Reflection;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Infrastructure.DI;

/// <summary>
/// #4948, #5023: the services that create a communication take the after-create step as an optional parameter (existing unit constructions keep
/// compiling), so this pins that the host's own composition supplies it. <c>TodoGenerationService</c> resolves the same registration on first use.
/// </summary>
public sealed class CommunicationAfterCreateStepRegistrationTests(CustomWebAppFactory factory) : IClassFixture<CustomWebAppFactory>
{
    [Theory]
    [InlineData(typeof(CommunicationService))]
    [InlineData(typeof(EmailUploadCaptureService))]
    [InlineData(typeof(IncomingCommunicationProcessor))]
    public void TheHost_RegistersTheStep_AndHandsItToTheWriter(Type writer)
    {
        var step = factory.Services.GetRequiredService<CoreAncestorAfterWriteRestamp>();
        var service = factory.Services.GetRequiredService(writer);

        writer.GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(f => f.FieldType == typeof(CoreAncestorAfterWriteRestamp)).GetValue(service)
            .Should().BeSameAs(step);
    }
}
