namespace Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;

/// <summary>
/// spaarke-rules-engine-r1 task 505 (FR-31; design 9.1), section <c>Rules:OfficeNotice</c>. The flag (ADR-018) defaults to off: the detector
/// is registered in the shared Communication engine (<c>CommunicationModule</c>), and a rung-3 detector that fires changes what the engine
/// reports for every inbound email, so it stays silent until the owner turns it on for an environment.
/// </summary>
internal sealed class OfficeNoticeOptions
{
    public const string SectionName = "Rules:OfficeNotice";

    /// <summary>The office-notice detector flag. False: <see cref="OfficeNoticeDetector.Detect"/> answers null and the processor answers "disabled".</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The offices whose mail is recognised, by sender domain and by the office's name in the text. Empty: the built-in list
    /// (<see cref="OfficeNoticeDefaults.Offices"/>). A firm's own list replaces it whole (the sender list is content, not logic).
    /// </summary>
    public List<OfficeNoticeOffice> Offices { get; set; } = [];

    /// <summary>The most characters of an email and its attachments that are read (a cost cap; the notice is at the top).</summary>
    public int MaxScanCharacters { get; set; } = 200_000;

    /// <summary>The most lines of a text that are tried as a title or a template fingerprint.</summary>
    public int MaxSignalLines { get; set; } = 80;

    internal IReadOnlyList<OfficeNoticeOffice> EffectiveOffices => Offices.Count > 0 ? Offices : OfficeNoticeDefaults.Offices;
}

/// <summary>One office: its ST.3 code, the domains it mails from (a sender's domain or any sub-domain) and the phrases that name it in a text.</summary>
internal sealed class OfficeNoticeOffice
{
    public string Office { get; set; } = string.Empty;

    public List<string> SenderDomains { get; set; } = [];

    public List<string> NamePhrases { get; set; } = [];
}

internal static class OfficeNoticeDefaults
{
    /// <summary>
    /// The built-in office list. Only the US office is built in: the US signal maps (task 209) are the content that exists. Another office
    /// is added with its signal map (task 512) through the options, so that no office is recognised without a map that can place its notices.
    /// </summary>
    internal static readonly IReadOnlyList<OfficeNoticeOffice> Offices =
    [
        new OfficeNoticeOffice
        {
            Office = "US",
            SenderDomains = ["uspto.gov"],
            // "United States Patent and Trademark" without "Office" so a text layer with a misread letter ("Offlce") still names the office.
            NamePhrases = ["United States Patent and Trademark", "Commissioner for Patents", "Commissioner for Trademarks", "USPTO"],
        },
    ];
}
