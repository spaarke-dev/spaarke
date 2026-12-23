// -----------------------------------------------------------------------------
// DocumentPointerSettingNames.cs
//
// #4203 item 2 (H9b) — the two document-pointer settings of the stamp BFF, the one value L2 writes to them, the column
// names and compare rule the check uses, and the step's gate, refusal codes and operator texts.
//
// This is the ONLY L2 production file that names either setting, and only this folder uses these constants
// (DocumentPointerSettingsGuardTests). L2 writes "true" or nothing: no code path writes another value or removes either
// setting.
// -----------------------------------------------------------------------------

namespace Sprk.Provisioning.ControlPlane.Handlers.DocumentPointerSettings;

/// <summary>The two settings and the value L2 writes.</summary>
public static class DocumentPointerSettingNames
{
    /// <summary>Set once every document with an item id has an equal copy.</summary>
    public const string BackfillComplete = "DocumentPointer__ItemIdBoundBackfillComplete";

    /// <summary>Set after the container migration's check has passed (or when no document has an item id).</summary>
    public const string StrictContainer = "DocumentPointer__StrictDerivedContainer";

    /// <summary>The only value L2 ever writes to either setting.</summary>
    public const string OnValue = "true";

    /// <summary>Both settings, in the order they are written.</summary>
    public static readonly IReadOnlyList<string> All = [BackfillComplete, StrictContainer];

    /// <summary>The state of one setting on one slot, read as .NET configuration binds a boolean.</summary>
    public static DocumentPointerSettingState StateOf(string? value)
        => value is null ? DocumentPointerSettingState.Absent
            : bool.TryParse(value, out var on) && on ? DocumentPointerSettingState.On
            : DocumentPointerSettingState.SetNotTrue;
}

/// <summary>What one slot holds for one setting.</summary>
public enum DocumentPointerSettingState
{
    /// <summary>The slot does not have the setting.</summary>
    Absent,

    /// <summary>The slot has it, and it reads as true.</summary>
    On,

    /// <summary>The slot has it with any other value: someone chose it.</summary>
    SetNotTrue,
}

/// <summary>
/// The document columns and compare rule. Mirrors <c>Spaarke.Dataverse.DocumentPointerBinding</c>, which L2 has no
/// reference to; DocumentPointerSettingsGuardTests pins the column names to that file.
/// </summary>
public static class DocumentPointerColumns
{
    /// <summary>The document's item id.</summary>
    public const string ItemId = "sprk_graphitemid";

    /// <summary>The copy of the item id.</summary>
    public const string BoundItemId = "sprk_graphitemidbound";

    /// <summary>The document's drive id.</summary>
    public const string DriveId = "sprk_graphdriveid";
}

/// <summary>Counts of one full pass over the documents that have an item id. Counts only: never an id.</summary>
public sealed record DocumentPointerCounts(int WithItemId, int Equal, int Empty, int Different)
{
    /// <summary>No document's copy is empty or different.</summary>
    public bool AllEqual => Empty == 0 && Different == 0;
}

/// <summary>H9b gate ids and operator texts.</summary>
public static class DocumentPointerSettingsGates
{
    /// <summary>Recorded when H9b completes, with its evidence and anything still owed.</summary>
    public const string Completed = "h9b-document-pointer-settings";

    /// <summary>Manual: some documents have an empty or different copy.</summary>
    public const string DocumentsNeedReview = "h9b-document-copies-need-review";

    /// <summary>Remedy for <see cref="DocumentsNeedReview"/>.</summary>
    public const string DocumentsNeedReviewRemedy =
        "Run scripts/Invoke-DocumentItemIdBoundBackfill.ps1 -EnvironmentUrl <env>: first with no switch (dry run), then " +
        "-Apply, then -Verify. It fills empty copies and never overwrites a different one: an administrator must decide " +
        "each of those. Then advance this gate, which runs the whole check again. No setting was turned off.";

    /// <summary>The next step while <see cref="DocumentPointerSettingNames.StrictContainer"/> is not set.</summary>
    public const string StrictOwedNext =
        "Run scripts/Invoke-DocumentContainerMigration.ps1 -BffBaseUrl <this environment's BFF address> -ApiScope " +
        "api://<its BFF app id>/.default -Verify (deployment guide §6.5). When it passes, and with the owner's go, set the setting to true on both BFF slots, as a slot setting.";

    /// <summary>The next step when a slot holds an explicit value other than true.</summary>
    public const string StrictExplicitNext =
        "A slot holds an explicit value other than true, which provisioning never overwrites. Decide what it should be. " +
        "To turn it on: " + StrictOwedNext;
}

/// <summary>H9b refusal codes (all Resumable).</summary>
public static class DocumentPointerSettingsRejectionCodes
{
    /// <summary>The run row was not found.</summary>
    public const string RunNotFound = "document-pointer-run-not-found";

    /// <summary>A required input is absent.</summary>
    public const string MissingInput = "document-pointer-missing-input";

    /// <summary>The Worker cannot be shown to read the copy, so no count would mean anything.</summary>
    public const string CannotReadBoundCopy = "document-pointer-cannot-read-bound-copy";

    /// <summary>A Dataverse read failed or was incomplete: never a partial pass.</summary>
    public const string DataverseReadFailed = "document-pointer-dataverse-read-failed";

    /// <summary>The BFF's settings could not be read.</summary>
    public const string SettingsReadFailed = "document-pointer-settings-read-failed";

    /// <summary>A setting could not be written.</summary>
    public const string SettingsWriteFailed = "document-pointer-settings-write-failed";

    /// <summary>A written setting does not read back as true on both slots.</summary>
    public const string ReadBackMismatch = "document-pointer-settings-read-back-mismatch";

    /// <summary>The BFF did not answer its health check.</summary>
    public const string BffUnhealthy = "document-pointer-bff-unhealthy";

    /// <summary>An unexpected fault.</summary>
    public const string InfrastructureError = "document-pointer-infrastructure-error";

    /// <summary>Another writer advanced the run.</summary>
    public const string ConcurrentWriteConflict = "document-pointer-concurrent-write-conflict";

    /// <summary>The run row was deleted while H9b was in flight.</summary>
    public const string RunDeletedDuringWrite = "document-pointer-run-deleted-during-write";
}
