// -----------------------------------------------------------------------------
// GuestExternalFlagRules.cs
//
// P2 B (H11b) — the pure rules of the Model 1 guest external flag, ported from scripts/Set-ExternalFlagForB2BGuests.ps1
// (Get-UpnEmail, Get-EmailDomain, Get-GuestClass, Get-Plan, -InternalUserIds and the -CustomerTenantIds guards), with one
// tightening: a guest is classified from BOTH its internalemailaddress domain and its UPN domain (each must be present and
// a valid DNS name), each resolved to its directory; when either is missing or invalid, a lookup finds no directory, or
// the two resolve to DIFFERENT directories, the guest is UNRESOLVED (never "customer"). Two domains of one directory
// classify normally (the script compares tenant ids, not domain strings). An address holding any non-ASCII character is
// unresolved, checked before any lower-casing (U+212A and U+0130 lower-case to ASCII letters).
//
//   class        decision
//   customer     home directory listed, or the systemuser is listed in intake customerStaffSystemUserIds (the script's
//                -InternalUserIds) -> never written (a stored true stops the switches at a review gate, never cleared)
//   other        home directory resolved and not listed -> sprk_isexternal = true, unless it already is
//   unresolved   never written; a stored true is kept (a person's decision); otherwise reviewed at a manual gate
//
// There is no unclassified mode: a guest is flagged only when its home directory resolves and is not a customer
// directory (NoUnclassifiedGuestFlagPathGuardTests).
// -----------------------------------------------------------------------------

using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sprk.Provisioning.ControlPlane.Handlers.GuestExternalFlag;

/// <summary>A guest's class (the script's customer / other / unresolved).</summary>
public enum GuestClass
{
    /// <summary>Home directory is one of the stamp's customer directories: the customer's licensed core users.</summary>
    Customer,

    /// <summary>Home directory resolves and is not a customer directory: an outsider.</summary>
    Other,

    /// <summary>No usable address, the two addresses disagree, or the domain does not resolve.</summary>
    Unresolved,
}

/// <summary>What H11b does with one guest.</summary>
public enum GuestAction
{
    /// <summary>Nothing to do.</summary>
    None,

    /// <summary>Write <c>sprk_isexternal = true</c> (an outsider whose flag is blank or false).</summary>
    SetExternal,

    /// <summary>An outsider already flagged — nothing to do.</summary>
    AlreadyExternal,

    /// <summary>Unresolved and already flagged: a person decided; kept, never cleared.</summary>
    KeptUnresolvedAlreadyExternal,

    /// <summary>Unresolved and not flagged: a person reviews it at the manual gate.</summary>
    ReviewUnresolved,

    /// <summary>A customer guest flagged true: reported for a person; H11b never clears it.</summary>
    ReviewCustomerFlaggedExternal,
}

/// <summary>Outcome of reading the run's customer directories.</summary>
public abstract record CustomerTenantListOutcome
{
    private CustomerTenantListOutcome()
    {
    }

    /// <summary>The listed directories (non-empty, no empty GUID, not the stamp's own).</summary>
    public sealed record Valid(IReadOnlySet<Guid> TenantIds) : CustomerTenantListOutcome;

    /// <summary>Refused, with the rejection code and the operator-facing reason.</summary>
    public sealed record Refused(string RejectionCode, string Diagnostic) : CustomerTenantListOutcome;
}

/// <summary>
/// The domain check of one guest: the domain of internalemailaddress and the domain of the UPN (both valid DNS names, to be
/// resolved and compared by TENANT ID, as the script does), or why there are not two.
/// </summary>
public sealed record GuestDomainCheck(string? EmailDomain, string? UpnDomain, string? UnresolvedReason)
{
    /// <summary>The distinct domains to resolve (one when both addresses name the same domain); empty when unresolved.</summary>
    public IReadOnlyList<string> Domains => UnresolvedReason is not null || EmailDomain is null || UpnDomain is null
        ? []
        : string.Equals(EmailDomain, UpnDomain, StringComparison.Ordinal) ? [EmailDomain] : [EmailDomain, UpnDomain];
}

/// <summary>The pure rules of the guest external flag.</summary>
public static class GuestExternalFlagRules
{
    private const string ExtMarker = "#EXT#";

    // A DNS name: labels of letters, digits and inner hyphens, at least two labels. Anything else is unresolved (and is
    // never placed in a Graph URL).
    private static readonly Regex DnsName = new(
        @"^(?=.{1,253}$)[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)+$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// The address Entra encoded in a guest UPN: <c>name_domain.com#EXT#@host.onmicrosoft.com</c> → <c>name@domain.com</c>.
    /// The LAST '_' before #EXT# separates local part and domain (a DNS domain has no '_'; a local part may).
    /// </summary>
    public static string? UpnEmail(string? domainName)
    {
        if (string.IsNullOrWhiteSpace(domainName))
        {
            return null;
        }
        var i = domainName.IndexOf(ExtMarker, StringComparison.OrdinalIgnoreCase);
        if (i <= 0)
        {
            return null;
        }
        var encoded = domainName[..i];
        var u = encoded.LastIndexOf('_');
        if (u <= 0 || u == encoded.Length - 1)
        {
            return null;
        }
        return encoded[..u] + "@" + encoded[(u + 1)..];
    }

    /// <summary>
    /// The lower-case domain of an email address; null when blank, malformed, itself an #EXT# name, or holding any
    /// non-ASCII character. The ASCII check runs BEFORE trimming and lower-casing: the Kelvin sign (U+212A) and U+0130
    /// lower-case to the ASCII letters 'k' and 'i', so a look-alike domain would otherwise become a customer domain.
    /// </summary>
    public static string? EmailDomain(string? email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Contains(ExtMarker, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var at = email.LastIndexOf('@');
        if (at <= 0 || at == email.Length - 1)
        {
            return null;
        }
        var domain = email[(at + 1)..];
        return HasNonAscii(domain) ? null : domain.Trim().ToLowerInvariant();
    }

    /// <summary>True when <paramref name="value"/> holds any character outside 7-bit ASCII.</summary>
    internal static bool HasNonAscii(string? value) => value is not null && value.Any(c => c > '\u007F');

    /// <summary>
    /// The domain of internalemailaddress and the domain of the UPN must BOTH be present and be valid DNS names; otherwise
    /// the guest is unresolved. Two different domains are not a refusal here: the caller resolves both and compares the
    /// tenant ids (contoso.com and contoso.co.uk verified in one directory classify normally; two directories are
    /// unresolved), as the script does.
    /// </summary>
    public static GuestDomainCheck CheckDomains(GuestSystemUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        // Any non-ASCII character in either address is unresolved (reviewed), never lower-cased into an ASCII domain.
        if (HasNonAscii(user.InternalEmailAddress))
        {
            return Unresolved("internalemailaddress holds a non-ASCII character");
        }
        if (HasNonAscii(user.DomainName))
        {
            return Unresolved("the user principal name holds a non-ASCII character");
        }
        var emailDomain = EmailDomain(user.InternalEmailAddress);
        var upnDomain = EmailDomain(UpnEmail(user.DomainName));
        if (emailDomain is null && upnDomain is null)
        {
            return Unresolved("no usable email address (internalemailaddress and the UPN both lack a domain)");
        }
        if (emailDomain is null)
        {
            return Unresolved("internalemailaddress has no usable domain");
        }
        if (upnDomain is null)
        {
            return Unresolved("the user principal name has no #EXT# address with a usable domain");
        }
        if (!DnsName.IsMatch(emailDomain))
        {
            return Unresolved("the email domain of internalemailaddress is not a valid DNS name");
        }
        if (!DnsName.IsMatch(upnDomain))
        {
            return Unresolved("the email domain of the user principal name is not a valid DNS name");
        }
        return new GuestDomainCheck(emailDomain, upnDomain, null);

        static GuestDomainCheck Unresolved(string reason) => new(null, null, reason);
    }

    /// <summary>The class of a resolved home directory.</summary>
    /// <remarks>
    /// KNOWN LIMIT: the class is decided by the DOMAIN of the guest's addresses, not by the directory the guest actually
    /// signs in from. An email one-time-passcode or Microsoft-account guest whose address is on a customer domain is
    /// classed Customer, so it is left unflagged — the error is toward unflagged, never toward flagging customer staff.
    /// The BFF's member sign-in check (WorkforceIdentity__CustomerTenantIds__N) is the backstop for that guest.
    /// </remarks>
    public static GuestClass ClassOf(Guid homeTenantId, IReadOnlySet<Guid> customerTenantIds)
    {
        ArgumentNullException.ThrowIfNull(customerTenantIds);
        return customerTenantIds.Contains(homeTenantId) ? GuestClass.Customer : GuestClass.Other;
    }

    /// <summary>
    /// The action for a guest of <paramref name="guestClass"/> whose sprk_isexternal is <paramref name="isExternal"/>.
    /// Only a stored true counts as a decision (false is the column default). Never an action that clears the flag.
    /// </summary>
    public static GuestAction ActionFor(GuestClass guestClass, bool? isExternal)
    {
        var flagged = isExternal == true;
        return guestClass switch
        {
            GuestClass.Customer => flagged ? GuestAction.ReviewCustomerFlaggedExternal : GuestAction.None,
            GuestClass.Other => flagged ? GuestAction.AlreadyExternal : GuestAction.SetExternal,
            GuestClass.Unresolved => flagged ? GuestAction.KeptUnresolvedAlreadyExternal : GuestAction.ReviewUnresolved,
            _ => throw new ArgumentOutOfRangeException(nameof(guestClass), guestClass, "Unknown guest class."),
        };
    }

    /// <summary>
    /// Reads the run's customer directories (the canonical JSON array POST /api/runs stored) and applies the script's
    /// guards: refused when absent or empty, when it holds the empty GUID, when it is malformed, and when it lists the
    /// stamp's own directory (<paramref name="stampTenantId"/>, the run's tenantId) or Spaarke's tenant
    /// (<paramref name="spaarkeTenantId"/>). Reject, never repair.
    /// </summary>
    public static CustomerTenantListOutcome ParseCustomerTenantIds(string? value, Guid stampTenantId, Guid spaarkeTenantId)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return new CustomerTenantListOutcome.Refused(GuestExternalFlagRejectionCodes.CustomerTenantsEmpty,
                "The run has no customer directories (intake customerWorkforceTenantIds is absent). H11b refuses rather than " +
                "treat every guest as foreign. Nothing was written.");
        }

        var ids = new List<Guid>();
        try
        {
            using var document = JsonDocument.Parse(value, new JsonDocumentOptions { MaxDepth = 2 });
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return Invalid("is not a JSON array");
            }
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.String || !Guid.TryParse(element.GetString()?.Trim(), out var id))
                {
                    return Invalid("holds a value that is not a tenant id (GUID)");
                }
                ids.Add(id);
            }
        }
        catch (JsonException)
        {
            return Invalid("is not valid JSON");
        }

        if (ids.Count == 0)
        {
            return new CustomerTenantListOutcome.Refused(GuestExternalFlagRejectionCodes.CustomerTenantsEmpty,
                "The run's customer directories (customerWorkforceTenantIds) are an empty list. H11b refuses rather than treat " +
                "every guest as foreign. Nothing was written.");
        }
        if (ids.Contains(Guid.Empty))
        {
            return new CustomerTenantListOutcome.Refused(GuestExternalFlagRejectionCodes.CustomerTenantsEmptyGuid,
                "The run's customer directories (customerWorkforceTenantIds) hold the empty GUID. Nothing was written.");
        }
        foreach (var id in ids)
        {
            if ((stampTenantId != Guid.Empty && id == stampTenantId) || (spaarkeTenantId != Guid.Empty && id == spaarkeTenantId))
            {
                return new CustomerTenantListOutcome.Refused(GuestExternalFlagRejectionCodes.CustomerTenantsStampDirectory,
                    $"The run's customer directories (customerWorkforceTenantIds) hold {id:D}, the stamp's own directory. A " +
                    "guest's home directory is never the stamp's; listed, it would make every customer staffer 'other'. List " +
                    "the customer's home directory (the stamp BFF's WorkforceIdentity__CustomerTenantIds__N), not the Spaarke " +
                    "tenant. Nothing was written.");
            }
        }
        return new CustomerTenantListOutcome.Valid(ids.ToHashSet());

        static CustomerTenantListOutcome Invalid(string what)
            => new CustomerTenantListOutcome.Refused(GuestExternalFlagRejectionCodes.CustomerTenantsInvalid,
                $"The run's customer directories (customerWorkforceTenantIds) value {what}. Nothing was written.");
    }
}
