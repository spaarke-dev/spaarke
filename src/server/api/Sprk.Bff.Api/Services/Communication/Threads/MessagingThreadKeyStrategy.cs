using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication.Models;

namespace Sprk.Bff.Api.Services.Communication.Threads;

/// <summary>
/// Message thread-key strategy (ADR-046 rule 5, as amended by A1). An outbound Message carries no channel key (the native
/// sender returns no provider thread id, r4 task 022), so it answers <see cref="ThreadKeyResolution.CreateNew"/> when the
/// request asks for it (<see cref="ThreadResolutionRequest.CreateWhenNoChannelKey"/>: an internal send filed under no record and
/// not routed to a Direct pair) and otherwise <see cref="ThreadKeyResolution.Skip"/>, so the fallback ladder files it into its
/// record's default thread. A key-less create writes no <c>sprk_communicationchannelref</c> row.
/// <para>
/// The <see cref="ThreadResolutionRequest.AcsThreadId"/> branch serves only the dormant inbound ACS ingest until task 023 removes
/// it: it looks up a <c>sprk_communicationchannelref</c> row by <c>sprk_externalref</c> and, on a create, writes that row.
/// </para>
/// </summary>
public sealed class MessagingThreadKeyStrategy : IThreadKeyStrategy
{
    private readonly IGenericEntityService _entityService;

    public MessagingThreadKeyStrategy(IGenericEntityService entityService)
        => _entityService = entityService;

    public CommunicationType SupportedType => CommunicationType.Message;

    public async Task<ThreadKeyResolution> ResolveAsync(ThreadResolutionRequest request, CancellationToken ct)
    {
        var acsThreadId = request.AcsThreadId;
        if (string.IsNullOrWhiteSpace(acsThreadId))
        {
            // No channel key (every outbound Message since task 022). An external post (RequireOpenDefaultThread) never sets
            // CreateWhenNoChannelKey, so it keeps the Open-only ladder.
            return request.CreateWhenNoChannelKey ? ThreadKeyResolution.CreateNew : ThreadKeyResolution.Skip;
        }

        var query = new QueryExpression("sprk_communicationchannelref")
        {
            ColumnSet = new ColumnSet("sprk_thread"),
            TopCount = 1,
            Criteria =
            {
                Conditions =
                {
                    new ConditionExpression("sprk_externalref", ConditionOperator.Equal, acsThreadId),
                    new ConditionExpression("sprk_channeltype", ConditionOperator.Equal, (int)CommunicationType.Message),
                },
            },
        };

        var result = await _entityService.RetrieveMultipleAsync(query, ct);
        if (result.Entities.Count > 0 &&
            result.Entities[0].GetAttributeValue<EntityReference>("sprk_thread") is { } threadRef)
        {
            return ThreadKeyResolution.Join(threadRef.Id);
        }

        // First message on this ACS thread — create a new thread and (below) its channel-ref row.
        return ThreadKeyResolution.CreateNew;
    }

    public async Task OnThreadCreatedAsync(Guid threadId, ThreadResolutionRequest request, CancellationToken ct)
    {
        var acsThreadId = request.AcsThreadId;
        if (string.IsNullOrWhiteSpace(acsThreadId))
            return; // a key-less create (CreateWhenNoChannelKey): no channel-ref row

        var channelRef = new Entity("sprk_communicationchannelref")
        {
            ["sprk_name"] = TruncateTo($"ACS: {acsThreadId}", 200),
            ["sprk_thread"] = new EntityReference("sprk_communicationthread", threadId),
            ["sprk_channeltype"] = new OptionSetValue((int)CommunicationType.Message),
            ["sprk_externalref"] = TruncateTo(acsThreadId, 400),
        };

        await _entityService.CreateAsync(channelRef, ct);
    }

    private static string TruncateTo(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];
}
