using Sprk.Bff.Api.Services.Communication.Models;

namespace Sprk.Bff.Api.Services.Communication.Channels;

/// <summary>
/// The Spaarke-native Message implementation of <see cref="ICommunicationChannelSender"/> (ADR-045 rule 4; ADR-046 Amendment A1,
/// messaging-communication-app-r4 task 022). A Message is sent by persisting it, so this sender transmits nothing and returns no
/// provider ids: <see cref="CommunicationService"/> writes the <c>sprk_communication</c> row, files it into its thread, enriches it,
/// owns it and announces it through the same pipeline <c>PostToRecordThreadAsync</c> uses ("same pipeline, no send").
/// </summary>
/// <remarks>
/// It stays registered as the Message sender so the send keeps one path through the existing dispatcher (ADR-045). It depends on no
/// ACS service, option or credential: a Message send works where <c>Communication:Acs</c> is not configured (ADR-028: no credential
/// site). The ACS identity, thread and ingest code is removed by task 023.
/// </remarks>
public sealed class MessagingChannelSender : ICommunicationChannelSender
{
    private readonly ILogger<MessagingChannelSender> _logger;

    public MessagingChannelSender(ILogger<MessagingChannelSender> logger)
        => _logger = logger;

    public CommunicationType SupportedType => CommunicationType.Message;

    public Task<ChannelSendResult> SendAsync(ChannelSendRequest request, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug(
            "Native message send: nothing to transmit; the message is delivered by its record | CorrelationId: {CorrelationId}",
            request.CorrelationId);

        return Task.FromResult(new ChannelSendResult { FromAddress = request.FromAddress });
    }
}
