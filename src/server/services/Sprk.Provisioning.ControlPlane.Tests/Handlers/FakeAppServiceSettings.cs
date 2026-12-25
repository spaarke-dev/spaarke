// -----------------------------------------------------------------------------
// FakeAppServiceSettings.cs
//
// The BFF's app settings on the production and staging slots, in memory, behind H4b's writer and reader seams. A merge runs
// the real writer's own merge (ArmAppServiceSettingsWriter.MergeAppSettings), production first, so what it keeps and changes
// is what the real one does. Shared by the H7c/H13 and H9 Direct message tests.
// -----------------------------------------------------------------------------

using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
using Sprk.Provisioning.ControlPlane.Handlers.CustomerOwnerTeams;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

internal sealed class FakeAppServiceSettings : IAppServiceSettingsWriter, IAppServiceSettingsReader
{
    public const string MergeLogEntry = "app-settings-merge";

    public Dictionary<string, Dictionary<string, string>> Slots { get; } = new(StringComparer.Ordinal)
    {
        [ArmAppServiceSettingsWriter.ProductionSlotName] = new(StringComparer.Ordinal) { ["Existing__Setting"] = "kept" },
        [ArmAppServiceSettingsWriter.StagingSlotName] = new(StringComparer.Ordinal) { ["Existing__Setting"] = "kept" },
    };

    public List<AppServiceSettingsWriteRequest> Merges { get; } = [];
    public List<AppServiceSettingsReadRequest> ReadRequests { get; } = [];

    /// <summary>Refuse the write of this slot (production comes first).</summary>
    public string? RefuseWriteOf { get; set; }

    /// <summary>Accept the write of this slot, but keep nothing.</summary>
    public string? IgnoreWriteOf { get; set; }
    public string? ReadFailure { get; set; }
    public Exception? Throws { get; set; }
    public Exception? ReadThrows { get; set; }

    /// <summary>Refuse every read once a merge has been asked for (a write's read-back).</summary>
    public string? ReadFailureAfterMerge { get; set; }

    /// <summary>Optional log shared with other fakes so a test can assert call ORDER across seams.</summary>
    public List<string>? CallLog { get; set; }

    /// <summary>An App Service that does not exist yet.</summary>
    public static FakeAppServiceSettings NoApp()
    {
        var fake = new FakeAppServiceSettings();
        foreach (var slot in fake.Slots.Values)
        {
            slot.Clear();
        }
        return fake;
    }

    /// <summary>Both slots hold both Direct message settings.</summary>
    public static FakeAppServiceSettings Configured()
    {
        var fake = new FakeAppServiceSettings();
        foreach (var slot in fake.Slots.Values)
        {
            foreach (var (name, value) in DirectMessageSettings.Values())
            {
                slot[name] = value;
            }
        }
        return fake;
    }

    public Task<AppServiceSettingsWriteResult> MergeAsync(AppServiceSettingsWriteRequest request, CancellationToken cancellationToken)
    {
        Merges.Add(request);
        CallLog?.Add(MergeLogEntry);
        if (Throws is not null)
        {
            throw Throws;
        }
        var written = new List<string>();
        foreach (var slot in new[] { ArmAppServiceSettingsWriter.ProductionSlotName, ArmAppServiceSettingsWriter.StagingSlotName })
        {
            if (slot == RefuseWriteOf)
            {
                return Task.FromResult<AppServiceSettingsWriteResult>(new AppServiceSettingsWriteResult.Failure($"HTTP 403 on the {slot} slot"));
            }
            var (settings, changed) = ArmAppServiceSettingsWriter.MergeAppSettings(Slots[slot], request.Settings, request.ExclusiveListKeys);
            if (changed.Count > 0 && slot != IgnoreWriteOf)
            {
                Slots[slot] = new Dictionary<string, string>(settings, StringComparer.Ordinal);
                written.Add(slot);
            }
        }
        return Task.FromResult<AppServiceSettingsWriteResult>(new AppServiceSettingsWriteResult.Success(written));
    }

    public Task<AppServiceSettingsReadResult> ReadAsync(AppServiceSettingsReadRequest request, CancellationToken cancellationToken)
    {
        ReadRequests.Add(request);
        if (ReadThrows is not null)
        {
            throw ReadThrows;
        }
        var refused = ReadFailure ?? (Merges.Count > 0 ? ReadFailureAfterMerge : null);
        return Task.FromResult<AppServiceSettingsReadResult>(refused is not null
            ? new AppServiceSettingsReadResult.Failure(refused)
            : new AppServiceSettingsReadResult.Read(Slots.ToDictionary(
                s => s.Key, s => ArmAppServiceSettingsWriter.SelectNamed(s.Value, request.Names), StringComparer.Ordinal)));
    }
}
