using Sprk.Bff.Api.Services.Communication.Models;

namespace Sprk.Bff.Api.Services.Communication.Threads;

/// <summary>
/// Message thread-key strategy (ADR-046 rule 5, as amended by A1). A Message carries no channel key (the native sender returns no
/// provider thread id, r4 task 022; the ACS thread id and its <c>sprk_communicationchannelref</c> lookup were removed by task 023),
/// so it answers <see cref="ThreadKeyResolution.CreateNew"/> when the request asks for it
/// (<see cref="ThreadResolutionRequest.CreateWhenNoChannelKey"/>: an internal send filed under no record and not routed to a
/// Direct pair) and otherwise <see cref="ThreadKeyResolution.Skip"/>, so the fallback ladder files it into its record's default
/// thread. A create writes no <c>sprk_communicationchannelref</c> row (that table is kept as history only).
/// </summary>
public sealed class MessagingThreadKeyStrategy : IThreadKeyStrategy
{
    public CommunicationType SupportedType => CommunicationType.Message;

    public Task<ThreadKeyResolution> ResolveAsync(ThreadResolutionRequest request, CancellationToken ct)
    {
        // An external post (RequireOpenDefaultThread) never sets CreateWhenNoChannelKey, so it keeps the Open-only ladder.
        return Task.FromResult(request.CreateWhenNoChannelKey ? ThreadKeyResolution.CreateNew : ThreadKeyResolution.Skip);
    }

    public Task OnThreadCreatedAsync(Guid threadId, ThreadResolutionRequest request, CancellationToken ct)
        => Task.CompletedTask; // a key-less create writes no channel-ref row
}
