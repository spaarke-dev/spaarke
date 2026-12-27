using Spaarke.Dataverse.Invariants;

namespace Sprk.Onboarding.Job.Mapping.Users;

/// <summary>
/// The stable codes of the users map. A code holds no value of a customer, so it is safe to log.
/// </summary>
public static class UserCodes
{
    // Why a row that names a source user fails.

    /// <summary>The map has no entry for the source user.</summary>
    public const string Unmapped = "user-unmapped";

    // The other codes are the BFF's (PersonAnswersContract).

    // Why a record's creator gives no acting user, beside the codes of a user who cannot be taken.

    public const string CreatorBlank = "creator-blank";

    public const string CreatorDeparted = "creator-departed";

    public const string CreatorContact = "creator-contact";

    public const string CreatorPlaceholder = "creator-placeholder";

    // Why a run stops.

    /// <summary>The BFF could not tell every person of the users map. The report's section <c>unresolvedUsers</c> has the cause per entry:
    /// after a failed read the stage can be run again as it is, after any other cause a record or the environment is repaired first.</summary>
    public const string Undecided = "ONBOARDING_USERS_UNDECIDED";

    // Why an entry was not told, beside the causes of the BFF (PersonAnswersContract).

    /// <summary>The BFF gave the entry no answer, or no cause this job knows.</summary>
    public const string CauseUnknown = "cause-unknown";

    /// <summary>The name under which a placeholder that was not told stands among the source users: no source user names it.</summary>
    public const string PlaceholderEntry = "departedPolicy";

    /// <summary>Whether the same question may be answered next time though nobody repaired anything.</summary>
    internal static bool IsPassing(string cause) => cause is PersonAnswersContract.CauseReadFailed or CauseUnknown;

    /// <summary>A code or a cause in words, for the report.</summary>
    internal static string Reason(string code) => code switch
    {
        Unmapped => "The source user is not in the users map.",
        PersonAnswersContract.UserNotUsable =>
            "The user principal name gives no user who can be taken: none, more than one, an application, or one outside the customer's business units.",
        PersonAnswersContract.UserDisabled => "The user is disabled; mark the person departed.",
        PersonAnswersContract.UserWithoutContact => "The user is linked to no contact.",
        PersonAnswersContract.UserContactShared => "Another user has the user's contact.",
        PersonAnswersContract.UserContactInactive => "The user's contact is not active.",
        PersonAnswersContract.UserContactDiffers => "The user's link and the user's sign-in name different contacts.",
        PersonAnswersContract.ContactLinked => "The entry names the contact of an enabled user.",
        PersonAnswersContract.ContactInactive => "The entry names a contact that is not active.",
        PersonAnswersContract.CauseReadFailed => "A read failed, so the person is not known. Run the stage again.",
        PersonAnswersContract.CauseReadUnproven =>
            "The server may not read a protected column this answer needs. An administrator grants the read, then the stage runs again.",
        PersonAnswersContract.CauseConfiguration =>
            "A setting, a column or the batch's source system is missing in this environment. An administrator repairs it, then the stage runs again.",
        PersonAnswersContract.CauseRecordIncomplete =>
            "The user's or the contact's record does not say what is asked, or two records say it. Repair the record, then run the stage again.",
        CauseUnknown => "The server gave no answer for this entry. Run the stage again.",
        _ => "The source user cannot be used.",
    };
}
