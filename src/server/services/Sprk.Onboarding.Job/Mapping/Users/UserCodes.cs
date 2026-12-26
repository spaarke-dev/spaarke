namespace Sprk.Onboarding.Job.Mapping.Users;

/// <summary>
/// The stable codes of the users map. A code holds no value of a customer, so it is safe to log.
/// </summary>
public static class UserCodes
{
    // Why a row that names a source user fails.

    /// <summary>The map has no entry for the source user.</summary>
    public const string Unmapped = "user-unmapped";

    /// <summary>No user has the user principal name.</summary>
    public const string NotFound = "user-not-found";

    /// <summary>More than one user has the user principal name.</summary>
    public const string Ambiguous = "user-ambiguous";

    /// <summary>The user is disabled; the author marks the person departed.</summary>
    public const string Disabled = "user-disabled";

    /// <summary>The user is an application user, not a person.</summary>
    public const string Application = "user-application";

    /// <summary>The user's business unit is not one of the customer's.</summary>
    public const string OutsideUnits = "user-outside-units";

    /// <summary>The user is linked to no contact.</summary>
    public const string WithoutContact = "user-without-contact";

    /// <summary>The user's contact is not active.</summary>
    public const string ContactInactive = "user-contact-inactive";

    /// <summary>The user's contact is linked from more than one user.</summary>
    public const string ContactShared = "user-contact-shared";

    /// <summary>A departed or contact entry names the contact of an enabled user.</summary>
    public const string ContactOfAUser = "user-contact-linked";

    // Why a record's creator gives no acting user, beside the codes of a user who was not found or may not act.

    public const string CreatorBlank = "creator-blank";

    public const string CreatorDeparted = "creator-departed";

    public const string CreatorContact = "creator-contact";

    public const string CreatorPlaceholder = "creator-placeholder";

    // Why a run stops.

    /// <summary>The job is not proven to read the link from a user to the contact, so an empty link says nothing.</summary>
    public const string LinkUnreadable = "ONBOARDING_USER_LINK_UNREADABLE";

    /// <summary>The job has no rule that tells the customer's business units.</summary>
    public const string UnitRuleMissing = "ONBOARDING_USER_UNIT_RULE_MISSING";

    /// <summary>A code in words, for the report.</summary>
    internal static string Reason(string code) => code switch
    {
        Unmapped => "The source user is not in the users map.",
        NotFound => "No user has the user principal name of the source user.",
        Ambiguous => "More than one user has the user principal name of the source user.",
        Disabled => "The user is disabled; mark the person departed.",
        Application => "The user is an application user, not a person.",
        OutsideUnits => "The user is outside the customer's business units.",
        WithoutContact => "The user is linked to no contact.",
        ContactInactive => "The user's contact is not active.",
        ContactShared => "The user's contact is linked from more than one user.",
        ContactOfAUser => "The entry names the contact of an enabled user.",
        _ => "The source user cannot be used.",
    };
}
