using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 037b (slice b2a; uac-r2 2026-12-11, run token item 3): THE inputs hash of a family wizard run, derived on the
/// server. The preview puts it in the run token; the commit re-derives it from its own re-composition and compares; the run row stores the
/// same canonical JSON and hash (<see cref="InputsHash.Canonical.Of"/>, the one factory), so one function feeds all three.
/// </summary>
/// <remarks>
/// <para><b>What goes in (uac-r2 b1 review K2).</b> Only values the server re-composes from the request: the family and basis right, the action,
/// the matter, and per requested member (in request order) its office code, the filing type and member key the server chose, its facts, its
/// approvers, approval date, target filing date and confirmation flag. Nothing that depends on what the caller can see (no duplicate finding,
/// no status, no existing right id), so a retry after a partial commit and a completer who sees less hash the same, and the hash is not a probe
/// of another person's view.</para>
/// <para><b>Canonical.</b> Fixed property order, facts sorted by name (ordinal, lower case), ids as "D", dates as yyyy-MM-dd, no whitespace.</para>
/// </remarks>
internal static class IpWizardRunInputs
{
    /// <summary>The canonical inputs JSON (the run row's <c>sprk_inputs</c>). Private: only <see cref="InputsHash.Canonical.Of"/> makes it, with its hash.</summary>
    private static string CanonicalJson(
        Guid familyId, Guid basisRightId, string action, IpFamilyWizardRequest request, IReadOnlyList<IpFamilyWizardMemberPreview> composed)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(composed);
        var requested = request.Members ?? [];
        if (composed.Count != requested.Count)
            throw new ArgumentException("The composition must hold one entry per requested member.", nameof(composed));

        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("family", familyId.ToString("D"));
            json.WriteString("basis", basisRightId.ToString("D"));
            json.WriteString("action", action);
            WriteId(json, "matter", request.MatterId);
            json.WriteStartArray("members");
            for (var i = 0; i < requested.Count; i++)
            {
                var asked = requested[i];
                var member = composed.Single(m => m.Index == i);
                json.WriteStartObject();
                json.WriteNumber("index", i);
                json.WriteString("office", (asked.Office ?? string.Empty).Trim().ToUpperInvariant());
                WriteId(json, "filingType", member.FilingTypeId);
                if (member.MemberKey is { } key)
                    json.WriteString("memberKey", key);
                else
                    json.WriteNull("memberKey");
                json.WriteStartObject("facts");
                foreach (var (name, value) in (asked.Facts ?? new Dictionary<string, string?>())
                             .Where(f => !string.IsNullOrWhiteSpace(f.Value))
                             .Select(f => (Name: f.Key.Trim().ToLowerInvariant(), Value: f.Value!.Trim()))
                             .OrderBy(f => f.Name, StringComparer.Ordinal))
                {
                    json.WriteString(name, value);
                }

                json.WriteEndObject();
                WriteId(json, "approvedByUser", asked.ApprovedByUserId);
                WriteId(json, "approvedByContact", asked.ApprovedByContactId);
                WriteDate(json, "approvedOn", asked.ApprovedOn);
                WriteDate(json, "targetFilingDate", asked.TargetFilingDate);
                json.WriteBoolean("confirmPossibleDuplicate", asked.ConfirmPossibleDuplicate);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// An inputs hash the server derived (uac-r2 b2a review K3): its only constructor is private and the only code that calls it is
    /// <see cref="Canonical.Of"/>, which makes the canonical JSON and its hash together (uac-r2 pass 2, K4), so the run binding
    /// (<see cref="IpWizardBindRequest.InputsHash"/>) and the run writer cannot be handed a free string or a hash of other JSON.
    /// </summary>
    internal sealed class InputsHash
    {
        private InputsHash(string value) => Value = value;

        /// <summary>The hash as the run token and the run row hold it (64 lower-case hex characters).</summary>
        internal string Value { get; }

        /// <summary>The hash's value (it is no secret: a hash of request-derived values).</summary>
        public override string ToString() => Value;

        /// <summary>
        /// Task 037b (b2b; uac-r2 b1+b2a pass 2, K4): THE canonical inputs of a run and their hash, made together by the ONE factory
        /// <see cref="Of"/> over the server's own re-composition. <see cref="IpWizardRunWriter.StartAsync"/> takes only this (with a bound run),
        /// so the row's <c>sprk_inputs</c> and <c>sprk_inputshash</c> are always this JSON and its hash, and the hash equals the one bound.
        /// </summary>
        internal sealed class Canonical
        {
            private Canonical(string json, InputsHash hash)
            {
                Json = json;
                Hash = hash;
            }

            /// <summary>The canonical inputs JSON (ids, codes, dates and member facts only).</summary>
            internal string Json { get; }

            /// <summary><see cref="IpWizardRunWriter.InputsHashOf"/> of <see cref="Json"/>.</summary>
            internal InputsHash Hash { get; }

            /// <summary>The ONE factory: the canonical JSON of the request as the server re-composed it, and its hash.</summary>
            internal static Canonical Of(
                Guid familyId, Guid basisRightId, string action, IpFamilyWizardRequest request, IReadOnlyList<IpFamilyWizardMemberPreview> composed)
            {
                var json = CanonicalJson(familyId, basisRightId, action, request, composed);
                return new Canonical(json, new InputsHash(IpWizardRunWriter.InputsHashOf(json)));
            }

            /// <summary>Printed as the hash only: the JSON holds member facts and approvers.</summary>
            public override string ToString() => Hash.Value;
        }
    }

    private static void WriteId(Utf8JsonWriter json, string name, Guid? id)
    {
        if (id is { } value)
            json.WriteString(name, value.ToString("D"));
        else
            json.WriteNull(name);
    }

    private static void WriteDate(Utf8JsonWriter json, string name, DateOnly? date)
    {
        if (date is { } value)
            json.WriteString(name, value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        else
            json.WriteNull(name);
    }
}

/// <summary>Task 037b (b2a; uac-r2 pass 2 K3): an issued run token and when it stops binding. Printed with the token redacted.</summary>
internal sealed record IpWizardIssuedRunToken(string Token, DateTimeOffset ExpiresOn)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Token = ").Append(IpWizardBindRequest.Redacted).Append(", ExpiresOn = ").Append(ExpiresOn);
        return true;
    }
}

/// <summary>Task 037b (b2a): what a run token carries. No person, name or record content.</summary>
/// <param name="Version">The payload version (<see cref="IpWizardRunTokenProtector.PayloadVersion"/>).</param>
/// <param name="RunId">The run id the server minted.</param>
/// <param name="FamilyId">The basis right's family.</param>
/// <param name="BasisRightId">The basis right.</param>
/// <param name="Action">The wizard action code.</param>
/// <param name="InputsHash">The inputs hash (<see cref="IpWizardRunInputs.InputsHash.Canonical.Of"/>).</param>
internal sealed record IpWizardRunTokenPayload(byte Version, Guid RunId, Guid FamilyId, Guid BasisRightId, string Action, string InputsHash);

/// <summary>
/// spaarke-ip-module-r1 task 037b (slice b2a; uac-r2 2026-12-11, run token, option b): the protected run token the family wizard's preview
/// issues and the commit and completion read. A binding handle, never authorization: the commit runs its full caller gate
/// (<see cref="IpWizardCallerGate"/>) fresh BEFORE it unprotects a token (<see cref="IpWizardRunBinding"/>).
/// </summary>
/// <remarks>
/// <para><b>Protection.</b> The application's existing Data Protection key ring, under <see cref="Purpose"/>, a purpose string used by nothing
/// else (pinned unique in the source tree by <c>IpWizardRunBindingGuardTests</c>), as an <see cref="ITimeLimitedDataProtector"/> with a
/// <see cref="Lifetime"/> of one hour. The expiry is checked twice: by the protector against the system clock, and here against the injected
/// <see cref="TimeProvider"/>; the stricter wins. The idiom is <c>RecordFamilyReader</c>'s continuation (Base64Url of the protected JSON).</para>
/// <para><b>Never logged.</b> The token appears in no log, telemetry, error or Decision Record; callers log at most
/// <see cref="RunReference"/> (a short hash of the run id).</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> (1) Existing: <c>RecordFamilyReader</c>'s continuation protector (its own purpose
/// and payload; a purpose shared between two token kinds would let one be replayed as the other). (2) Extension: none: a token kind needs its
/// own purpose by design; the idiom and key ring are reused. (3) Cost of doing nothing: uac-r2's run-binding condition (1) (only a server-minted
/// run id binds) cannot be met: the browser would send a bare GUID the server cannot tell from a guessed one.</para>
/// </remarks>
internal sealed class IpWizardRunTokenProtector
{
    /// <summary>The Data Protection purpose of the run token. Used by nothing else.</summary>
    internal const string Purpose = "Sprk.Bff.Api.Services.Ip.IpWizardRunTokenProtector.RunToken.v1";

    /// <summary>The payload version this build writes and reads.</summary>
    internal const byte PayloadVersion = 1;

    /// <summary>How long a token binds after the preview that issued it.</summary>
    internal static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private readonly ITimeLimitedDataProtector _protector;
    private readonly TimeProvider _time;

    public IpWizardRunTokenProtector(IDataProtectionProvider dataProtection, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(dataProtection);
        _protector = dataProtection.CreateProtector(Purpose).ToTimeLimitedDataProtector();
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <summary>The token for <paramref name="payload"/>, valid for <see cref="Lifetime"/> from now, and when it stops binding.</summary>
    internal IpWizardIssuedRunToken Issue(IpWizardRunTokenPayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        var expiresOn = _time.GetUtcNow() + Lifetime;
        return new IpWizardIssuedRunToken(Base64Url.EncodeToString(_protector.Protect(bytes, expiresOn)), expiresOn);
    }

    /// <summary>
    /// The payload of <paramref name="token"/>, or <c>null</c> when it is missing, malformed, tampered with, protected under another purpose
    /// or key ring, expired, of another version or incomplete. One <c>null</c> for all of them: the caller turns it into its generic refusal.
    /// </summary>
    internal IpWizardRunTokenPayload? TryRead(string? token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 4096)
            return null;
        try
        {
            var bytes = _protector.Unprotect(Base64Url.DecodeFromChars(token), out var expiration);
            if (expiration <= _time.GetUtcNow())
                return null;
            var payload = JsonSerializer.Deserialize<IpWizardRunTokenPayload>(bytes);
            return payload is { Version: PayloadVersion } p && p.RunId != Guid.Empty && p.FamilyId != Guid.Empty && p.BasisRightId != Guid.Empty
                   && !string.IsNullOrEmpty(p.Action) && !string.IsNullOrEmpty(p.InputsHash)
                ? p
                : null;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>A short, one-way reference to a run id for logs (never the token, never the id itself).</summary>
    internal static string RunReference(Guid runId) =>
        Convert.ToHexStringLower(SHA256.HashData(runId.ToByteArray()))[..12];
}
