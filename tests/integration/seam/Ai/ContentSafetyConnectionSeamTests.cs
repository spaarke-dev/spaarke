using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Telemetry;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Ai;

/// <summary>
/// The client that <see cref="AiSafetyModule"/> registers for Content Safety, against a real server on the loopback address: an idle
/// connection is used again, one that the server has closed is replaced, and a request that the server has read is never sent again.
/// </summary>
public sealed class ContentSafetyConnectionSeamTests
{
    [Fact]
    public async Task ASecondCheck_UsesTheIdleConnection()
    {
        await using var server = new Server();
        using var provider = Provider(server);

        (await ScanAsync(provider)).FailedOpen.Should().BeFalse();
        (await ScanAsync(provider)).FailedOpen.Should().BeFalse();

        server.RequestsPerConnection.Should().Equal(2);
    }

    [Fact]
    public async Task ACheckAfterTheServerClosedTheIdleConnection_IsAnsweredOnANewOne()
    {
        await using var server = new Server { ClosesAfterAnAnswer = true };
        using var provider = Provider(server);

        (await ScanAsync(provider)).FailedOpen.Should().BeFalse();
        await server.ClosedAsync();
        var second = await ScanAsync(provider);

        second.FailedOpen.Should().BeFalse();
        second.LatencyMs.Should().BeLessThan(PromptShieldService.DefaultTimeoutMs);
        server.RequestsPerConnection.Should().Equal(1, 1);
    }

    [Fact]
    public async Task ARequestThatTheServerHasRead_IsNotSentAgain()
    {
        await using var server = new Server { Answers = 1 };
        using var provider = Provider(server);

        (await ScanAsync(provider)).FailedOpen.Should().BeFalse();
        (await ScanAsync(provider)).FailedOpen.Should().BeTrue();

        server.RequestsPerConnection.Should().Equal(2);
    }

    private static async Task<PromptShieldResult> ScanAsync(IServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPromptShieldService>().ScanAsync(new PromptShieldRequest("hello"));
    }

    private static ServiceProvider Provider(Server server)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AiSafetyModule.EndpointConfigKey] = $"https://127.0.0.1:{server.Port}/",
            [ContentSafetyAuthHandler.ApiKeyConfigKey] = "test",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<AiTelemetry>();
        services.AddAiSafetyModule(configuration, new TestingEnvironment());

        // The module's own handler, which here also trusts the server's certificate.
        services.AddHttpClient(PromptShieldService.HttpClientName).ConfigurePrimaryHttpMessageHandler((handler, _) =>
            ((SocketsHttpHandler)handler).SslOptions.RemoteCertificateValidationCallback =
                (_, certificate, _, _) => certificate?.GetCertHashString() == server.CertificateHash);
        return services.BuildServiceProvider();
    }

    private sealed class TestingEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "Sprk.Bff.Api.Tests";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class Server : IAsyncDisposable
    {
        private const string Clean = """{"userPromptAnalysis":{"attackDetected":false},"documentsAnalysis":[]}""";

        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly X509Certificate2 _certificate = Certificate();
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentQueue<int[]> _connections = [];
        private readonly Task _accepting;
        private int _requests;

        public Server()
        {
            _listener.Start();
            _accepting = AcceptAsync();
        }

        public bool ClosesAfterAnAnswer { get; init; }

        /// <summary>The server reads every request, and closes the connection instead of answering once it has given this many answers.</summary>
        public int Answers { get; init; } = int.MaxValue;

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public string CertificateHash => _certificate.GetCertHashString();
        public IEnumerable<int> RequestsPerConnection => _connections.Select(c => c[0]);

        /// <summary>Returns when the end of every connection has reached the client's side.</summary>
        public async Task ClosedAsync()
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
                .Any(c => c.RemoteEndPoint.Port == Port && c.State == TcpState.Established))
            {
                await Task.Delay(20, limit.Token);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            await _accepting;
            _certificate.Dispose();
            _stop.Dispose();
        }

        private async Task AcceptAsync()
        {
            var open = new List<Task>();
            try
            {
                while (true)
                {
                    open.Add(ServeAsync(await _listener.AcceptTcpClientAsync(_stop.Token)));
                }
            }
            catch (OperationCanceledException)
            {
            }

            await Task.WhenAll(open);
        }

        private async Task ServeAsync(TcpClient client)
        {
            var requests = new int[1];
            _connections.Enqueue(requests);
            using (client)
            {
                try
                {
                    await using var stream = new SslStream(client.GetStream());
                    await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate }, _stop.Token);
                    while (await ReadRequestAsync(stream))
                    {
                        requests[0]++;
                        if (Interlocked.Increment(ref _requests) > Answers)
                        {
                            return;
                        }

                        await stream.WriteAsync(Encoding.ASCII.GetBytes(
                            $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Clean.Length}\r\n\r\n{Clean}"), _stop.Token);
                        if (ClosesAfterAnAnswer)
                        {
                            return;
                        }
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException)
                {
                    // The test is over, or the client closed its side.
                }
            }
        }

        /// <summary>Reads one request whole. False when the client has closed the connection.</summary>
        private async Task<bool> ReadRequestAsync(Stream stream)
        {
            var text = new StringBuilder();
            var buffer = new byte[4096];
            while (true)
            {
                var read = await stream.ReadAsync(buffer, _stop.Token);
                if (read == 0)
                {
                    return false;
                }

                text.Append(Encoding.ASCII.GetString(buffer, 0, read));
                var parts = text.ToString().Split("\r\n\r\n", 2);
                if (parts.Length == 2)
                {
                    var length = parts[0].Split("\r\n").Single(h => h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
                    if (parts[1].Length == int.Parse(length.Split(':')[1]))
                    {
                        return true;
                    }
                }
            }
        }

        private static X509Certificate2 Certificate()
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

            // Windows needs the key in a key store for a server certificate.
            return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
        }
    }
}
