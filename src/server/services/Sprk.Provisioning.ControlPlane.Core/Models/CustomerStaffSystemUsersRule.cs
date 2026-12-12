// -----------------------------------------------------------------------------
// CustomerStaffSystemUsersRule.cs
//
// P2 B (H11b). The ONE rule for the OPTIONAL intake value `customerStaffSystemUserIds`: the Dataverse systemuser ids of
// guests a person has confirmed are customer staff (the -InternalUserIds of scripts/Set-ExternalFlagForB2BGuests.ps1).
// H11b treats a listed guest as customer staff: never flagged, never reviewed as unresolved, recorded by id in evidence.
// A listed id that is not one of the environment's guests is reported in evidence, not refused (the list is written
// before the stamp's systemusers exist).
//
// Applied by POST /api/runs (400 before the run guard, the registry, Cosmos or the enqueue; the canonical value is
// stored) and again by H11b before it reads anything (defence in depth: external-flag-customer-staff-ids-invalid).
//
// RULES — absent or blank: no listed staff. Otherwise a JSON array of 1..MaxUsers distinct, non-zero GUID strings;
// stored canonical (lowercase "D", input order). Reject, never repair. Model 2 runs may carry it; H11b skips Model 2.
//
// §11 justification — Existing: CustomerWorkforceTenantsRule is the same "one intake rule, shared by endpoint and
// handler" shape for a list of GUIDs. Extension: that rule's tenant semantics (required, CIAM and Spaarke refusals) do
// not apply to systemuser ids; this is a sibling. Cost of doing nothing: a customer staffer whose address does not
// resolve to a customer directory blocks every Model 1 run at h11b-guest-home-directory-unresolved with no way to say
// "this one is staff" other than flagging them external, which is wrong.
// -----------------------------------------------------------------------------

using System.Text.Json;
using Sprk.Provisioning.ControlPlane.Models;

namespace Sprk.Provisioning.ControlPlane.Core.Models;

/// <summary>The intake rule for <c>customerStaffSystemUserIds</c> (P2 B, H11b).</summary>
public static class CustomerStaffSystemUsersRule
{
    /// <summary>Rejection code: not a JSON array of 1..<see cref="MaxUsers"/> distinct, non-zero systemuser ids.</summary>
    public const string InvalidRejectionCode = "customer-staff-ids-invalid";

    /// <summary>Most systemusers one run may list (H11's own user limit; bounds the value).</summary>
    public const int MaxUsers = 500;

    /// <summary>Longest accepted raw value — <see cref="MaxUsers"/> quoted GUIDs with JSON punctuation fit inside it.</summary>
    public const int MaxValueLength = 24 * 1024;

    private const int MaxEchoedLength = 64;

    /// <summary>Validates the run's value (absent or blank = no listed staff).</summary>
    public static CustomerStaffSystemUsersOutcome Validate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return new CustomerStaffSystemUsersOutcome.Absent();
        }

        var key = IntakeParameterCatalog.CustomerStaffSystemUserIds;
        if (value.Length > MaxValueLength)
        {
            return Invalid($"'{key}' is longer than {MaxValueLength} characters; it must be a JSON array of at most {MaxUsers} systemuser ids.");
        }

        var ids = new List<Guid>();
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(value, new JsonDocumentOptions { MaxDepth = 2 });
        }
        catch (JsonException)
        {
            return Invalid($"'{key}' value '{Echo(value)}' is not a JSON array of systemuser ids (e.g. [\"<systemuser-guid>\"]).");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return Invalid($"'{key}' value '{Echo(value)}' is not a JSON array of systemuser ids (e.g. [\"<systemuser-guid>\"]).");
            }
            var count = document.RootElement.GetArrayLength();
            if (count < 1 || count > MaxUsers)
            {
                return Invalid($"'{key}' lists {count} systemuser ids; between 1 and {MaxUsers} are accepted (omit the key for none).");
            }
            var i = 0;
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.String
                    || !Guid.TryParse(element.GetString()?.Trim(), out var id)
                    || id == Guid.Empty)
                {
                    return Invalid($"'{key}'[{i}] is not a systemuser id (a non-zero GUID string).");
                }
                if (ids.Contains(id))
                {
                    return Invalid($"'{key}'[{i}] = {id:D} is listed twice.");
                }
                ids.Add(id);
                i++;
            }
        }

        return new CustomerStaffSystemUsersOutcome.Valid(ids, Canonical(ids));

        static CustomerStaffSystemUsersOutcome Invalid(string diagnostic)
            => new CustomerStaffSystemUsersOutcome.Invalid(InvalidRejectionCode, diagnostic);
    }

    /// <summary>The canonical stored form: a JSON array of lowercase "D" GUIDs, in the given order.</summary>
    public static string Canonical(IEnumerable<Guid> ids)
        => JsonSerializer.Serialize(ids.Select(t => t.ToString("D")).ToArray());

    private static string Echo(string value)
    {
        var head = value.Length > MaxEchoedLength ? value[..MaxEchoedLength] + "…" : value;
        return new string(head.Select(c => char.IsControl(c) ? '?' : c).ToArray());
    }
}

/// <summary>Result of <see cref="CustomerStaffSystemUsersRule.Validate"/>.</summary>
public abstract record CustomerStaffSystemUsersOutcome
{
    private CustomerStaffSystemUsersOutcome()
    {
    }

    /// <summary>The key is absent or blank: no listed staff.</summary>
    public sealed record Absent : CustomerStaffSystemUsersOutcome;

    /// <summary>Usable: the systemuser ids (input order) and the canonical stored value.</summary>
    public sealed record Valid(IReadOnlyList<Guid> SystemUserIds, string CanonicalValue) : CustomerStaffSystemUsersOutcome;

    /// <summary>Refused, with the rejection code and an operator-facing diagnostic.</summary>
    public sealed record Invalid(string RejectionCode, string Diagnostic) : CustomerStaffSystemUsersOutcome;
}
