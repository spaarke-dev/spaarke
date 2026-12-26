namespace Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;

/// <summary>
/// spaarke-rules-engine-r1 task 505 (FR-31; design 9.1 step 6): tells a foreign associate's report and a client's instruction, which arrive
/// as email but are instructions and not office events, from everything else. They are handed to the docketing intake harness (task 511,
/// request types <c>ip-report</c> and <c>ip-instruction</c>), never to the office-event path.
/// </summary>
/// <remarks>
/// <para>Deterministic and conservative in the direction that costs least: a message is routed only when it names an asset (an application,
/// serial, registration or patent number, or a foreign number such as <c>EP27792942</c>) AND carries an instruction or report phrase. An error
/// either way is soft: a report that is not recognised stays in the ordinary association ladder and a person sees it there, and a message routed
/// by mistake reaches the harness's own review. The phrase lists are content, not logic, and are tuned on the synthetic task 012 corpus;
/// they are a floor for ordinary wording, not a classifier (U-11: widen with redacted real mail before relying on it).</para>
/// <para>The office's own mail never reaches this method (the caller passes false for a sender on an office domain).</para>
/// </remarks>
internal static class OfficeNoticeRouting
{
    /// <summary>The harness request type the text calls for, or null when it is neither a report nor an instruction about an asset. A time-out is thrown, never answered as null.</summary>
    internal static DocketIntakeRequestType? Classify(string scan, OfficeNoticePatterns patterns)
    {
        if (!patterns.AssetReference.IsMatch(scan))
        {
            return null;
        }

        if (patterns.Instruction.IsMatch(scan))
        {
            return DocketIntakeRequestType.IpInstruction;
        }

        return patterns.Report.IsMatch(scan) ? DocketIntakeRequestType.IpReport : null;
    }
}
