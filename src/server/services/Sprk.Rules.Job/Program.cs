using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;

namespace Sprk.Rules.Job;

/// <summary>
/// One execution: receive one message, process it, exit (Container Apps Job, started by the length of the request queue).
/// Exit codes: 0 = settled, or no message waiting; 1 = failed, the broker delivers it again; 2 = the settings are wrong.
/// </summary>
internal static class Program
{
    /// <summary>
    /// Longer than the message lock. After a failed run its message is still counted by the scaler but locked, so an execution starts at once;
    /// it waits here for the lock to lapse instead of ending and being started again every 30 seconds.
    /// </summary>
    private static readonly TimeSpan ReceiveWait = TimeSpan.FromSeconds(330);

    private static async Task<int> Main()
    {
        JobSettings settings;
        try
        {
            settings = JobSettings.Load(Environment.GetEnvironmentVariable);
        }
        catch (InvalidOperationException ex)
        {
            JsonLog.Write("error", "SettingsError", new() { ["detail"] = ex.Message });
            return 2;
        }

        try
        {
            var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions { ManagedIdentityClientId = settings.ClientId });
            await using var bus = new ServiceBusClient(settings.ServiceBusNamespace, credential);
            await using var receiver = bus.CreateReceiver(settings.RequestQueue);
            await using var sender = bus.CreateSender(settings.CompletionQueue);
            var received = await receiver.ReceiveMessageAsync(ReceiveWait).ConfigureAwait(false);
            if (received is null)
            {
                JsonLog.Write("information", "NoMessage");
                return 0;
            }

            // The only run kind so far does nothing (piece 414b); the preview and the docket build come with 414d and 415.
            var processor = new RunProcessor(
                new BlobRunStore(new BlobContainerClient(settings.ContainerUri, credential)),
                new ServiceBusCompletionSender(sender, TimeProvider.System),
                (_, _) => Task.CompletedTask,
                KeepAlive.Lease,
                KeepAlive.MessageLock,
                TimeProvider.System);
            return await processor.ProcessAsync(new ServiceBusRunMessage(receiver, received), CancellationToken.None).ConfigureAwait(false) ? 0 : 1;
        }
        catch (Exception ex)
        {
            // Not settled: the lock lapses and the broker delivers the message again.
            JsonLog.Write("error", "ExecutionFailed", JsonLog.Describe(ex));
            return 1;
        }
    }
}
