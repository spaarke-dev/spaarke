namespace Spaarke.Dataverse;

/// <summary>
/// The one rule for "this <c>systemuser</c> row is a PERSON" when a name is about to be shown (owner rule 2026-10-13): it has no
/// <c>applicationid</c> AND its <c>accessmode</c> is not Support User (3) or Non-interactive (4). SYSTEM, INTEGRATION and the other
/// service accounts are non-interactive users without an <c>applicationid</c>, so "no applicationid" alone is not enough. A
/// DISABLED person is still a person (their name still belongs on what they did).
/// </summary>
public static class SystemUserPerson
{
    /// <summary><c>systemuser.accessmode</c> = Support User.</summary>
    public const int AccessModeSupportUser = 3;

    /// <summary><c>systemuser.accessmode</c> = Non-interactive.</summary>
    public const int AccessModeNonInteractive = 4;

    /// <summary>
    /// True only when the user has no application id and a known access mode that is neither Support User nor Non-interactive.
    /// An unknown access mode (<paramref name="accessMode"/> null: not read, or an odd shape) is NOT a person — fail toward showing
    /// no name rather than a service account's.
    /// </summary>
    public static bool IsPerson(bool hasApplicationId, int? accessMode) =>
        !hasApplicationId && accessMode is not null and not (AccessModeSupportUser or AccessModeNonInteractive);
}
