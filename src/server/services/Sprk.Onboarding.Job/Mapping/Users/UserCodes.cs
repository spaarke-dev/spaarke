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

    /// <summary>The BFF could not tell every person of the users map; run the stage again.</summary>
    public const string Undecided = "ONBOARDING_USERS_UNDECIDED";

    /// <summary>A code in words, for the report.</summary>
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
        _ => "The source user cannot be used.",
    };
}
