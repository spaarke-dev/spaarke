using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Api.Office.Errors;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Engine.Rungs;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Office;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.Auth.SpeAdmin;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// bff-test-host-sharing-r1 task 010: one shared host per test class for the email-capture save path. It registers, once, what
/// the per-test hosts registered with <c>WithWebHostBuilder</c>, each forwarding to the current test's <see cref="Capture"/> and
/// <see cref="Communications"/> (set by the test; <c>OfficeEmailDocumentCommunicationLinkTests.Host(..)</c> is the example).
/// A class that swaps more seams derives its fixture from this one: override <c>ConfigureWebHost</c>, call the base first, and
/// add a <c>SharedHost.CreateSlot&lt;T&gt;()</c> per seam (register its <c>Proxy</c> after <c>RemoveAll&lt;T&gt;()</c>).
/// </summary>
/// <remarks>
/// <see cref="Capture"/> is unset before every test, so a request made before the test sets it fails loudly instead of
/// reaching the previous test's store. The world, the caches and the ownership double are reset by the base shared mode.
/// The capture service is registered scoped (it was a singleton) so each request takes the current test's; its only
/// consumer, <c>OfficeService</c>, is scoped.
/// </remarks>
public class OfficeVersionSaveCaptureHost : OfficeVersionSaveTestWebAppFactory
{
    public OfficeVersionSaveCaptureHost()
    {
        Capture = SharedHost.CreateSlot<CaptureArrangement>();
        Communications = SharedHost.CreateSlot<ICommunicationDataverseService>();
    }

    /// <summary>The current test's capture, filing collaborators, enricher Graph and log recorder.</summary>
    public Slot<CaptureArrangement> Capture { get; }

    /// <summary>The current test's communication store: the host's <see cref="ICommunicationDataverseService"/>.</summary>
    public Slot<ICommunicationDataverseService> Communications { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<EmailUploadCaptureService>();
            services.AddScoped(_ => Capture.Current.CaptureService);
            services.RemoveAll<ICommunicationDataverseService>();
            services.AddSingleton(Communications.Proxy);
            services.RemoveAll<ReconciledEmailFiling>();
            services.AddScoped(sp => new ReconciledEmailFiling(
                Capture.Current.Resolver, Capture.Current.Communications, Capture.Current.Probe,
                sp.GetRequiredService<SecureChildReconciler>(), sp.GetRequiredService<CoreAncestorRestamper>(),
                NullLogger<ReconciledEmailFiling>.Instance));

            // The per-test host replaced the enricher only when the test gave a Graph; otherwise it kept the registered one.
            services.RemoveAll<OfficeEmailEnricher>();
            services.AddScoped(sp => Capture.Current.EnricherGraph is { } enricherGraph
                ? new OfficeEmailEnricher(enricherGraph, NullLogger<OfficeEmailEnricher>.Instance)
                : ActivatorUtilities.CreateInstance<OfficeEmailEnricher>(sp));

            // Loggers are created once per host, so the recorder is reached per log call: none while the test gave none.
            services.AddSingleton<ILoggerProvider>(new ForwardingLoggerProvider(
                () => Capture.IsSet ? Capture.Current.Logs : null));
        });
    }

    /// <summary>What one test's <c>Host(..)</c> built.</summary>
    public sealed record CaptureArrangement(
        EmailUploadCaptureService CaptureService,
        IDataverseService Communications,
        IncomingAssociationResolver Resolver,
        CallerRecordAccessProbe Probe,
        IGraphClientFactory? EnricherGraph,
        RecordingLoggerProvider? Logs);

    /// <summary>A logger provider registered once whose loggers write to the current test's recorder, if it gave one.</summary>
    private sealed class ForwardingLoggerProvider(Func<RecordingLoggerProvider?> current) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new ForwardingLogger(categoryName, current);

        public void Dispose()
        {
        }

        private sealed class ForwardingLogger(string category, Func<RecordingLoggerProvider?> current) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => current()?.CreateLogger(category).IsEnabled(logLevel) ?? false;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                current()?.CreateLogger(category).Log(logLevel, eventId, state, exception, formatter);
        }
    }
}
