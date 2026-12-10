using System.Text;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

// Request / result DTOs and the closed vocabulary of IAgreementAi.ExtractKeyTermsAsync (specialist-legal-agents-contracts-r2 task 022, FR-19).
// SDAP-domain types only: nothing here names an OpenAI, Microsoft.Extensions.AI or other AI-internal type (ADR-013 facade boundary).
// The column format is the accelerator's (src/accelerators/core/shared-references/key-term-columns.md and core/schemas/key-term-columns.schema.json);
// the Category member is the one addition: the caller states, per column, whether it asks for contract terms or for personal data.

/// <summary>
/// The closed set of categories a key-term column belongs to. Exactly one is <see cref="ContractTerm"/>, the only one a column may have and still be
/// extracted; the other six are the personal-data categories the accelerator's rule names (identity numbers, bank details, home addresses, dates of birth,
/// pay, health), and a column in any of them is refused before any model call. The category is the CALLER's statement, never inferred from the column's
/// label or capture text: a <see cref="ContractTerm"/> column labelled "Home address" is accepted (the notice address of a party is a contract term).
/// </summary>
public static class AgreementKeyTermCategories
{
    /// <summary>A term of the agreement itself (a party's name, a date, a cap, a notice period, a registered office): the only extractable category.</summary>
    public const string ContractTerm = "contract-term";

    public const string IdentityNumber = "identity-number";

    public const string BankDetails = "bank-details";

    public const string HomeAddress = "home-address";

    public const string DateOfBirth = "date-of-birth";

    public const string Pay = "pay";

    public const string Health = "health";

    /// <summary>The personal-data categories: refused.</summary>
    public static readonly IReadOnlyList<string> PersonalData = [IdentityNumber, BankDetails, HomeAddress, DateOfBirth, Pay, Health];

    /// <summary>Every category.</summary>
    public static readonly IReadOnlyList<string> All = [ContractTerm, .. PersonalData];

    public static bool IsKnown(string? category) => category is not null && All.Contains(category, StringComparer.Ordinal);

    public static bool IsPersonalData(string? category) => category is not null && PersonalData.Contains(category, StringComparer.Ordinal);
}

/// <summary>The column types of <c>key-term-columns.schema.json</c>; the type decides the normalised form of a cell's value (see the Action's prompt).</summary>
public static class AgreementKeyTermTypes
{
    public const string Text = "text";

    public const string Date = "date";

    public const string Duration = "duration";

    public const string Amount = "amount";

    public const string Percent = "percent";

    public const string Choice = "choice";

    public const string YesNo = "yes-no";

    public static readonly IReadOnlyList<string> All = [Text, Date, Duration, Amount, Percent, Choice, YesNo];

    public static bool IsKnown(string? type) => type is not null && All.Contains(type, StringComparer.Ordinal);
}

/// <summary>The four states of a cell (<c>key-term-columns.md</c> "Cells"). <see cref="NotStated"/> is a finding, never a blank cell.</summary>
public static class AgreementKeyTermStates
{
    /// <summary>The agreement states the term.</summary>
    public const string Found = "found";

    /// <summary>The agreement is silent. Never filled with a market norm.</summary>
    public const string NotStated = "not-stated";

    /// <summary>The wording supports more than one reading, or conflicts with another provision.</summary>
    public const string Unclear = "unclear";

    /// <summary>The text could not be read, the value fits none of the column's values, or (set by the facade) the quote was not found in the agreement text.</summary>
    public const string NeedsReview = "needs-review";

    public static readonly IReadOnlyList<string> All = [Found, NotStated, Unclear, NeedsReview];

    public static bool IsKnown(string? state) => state is not null && All.Contains(state, StringComparer.Ordinal);
}

/// <summary>The ratings of a topic column's cell (the library review's own set, as strings). Present on a cell if and only if its column has a topic.</summary>
public static class AgreementKeyTermRatings
{
    public const string Green = "GREEN";

    public const string Yellow = "YELLOW";

    public const string Red = "RED";

    public const string NotApplicable = "N/A";

    public static readonly IReadOnlyList<string> All = [Green, Yellow, Red, NotApplicable];

    public static bool IsKnown(string? rating) => rating is not null && All.Contains(rating, StringComparer.Ordinal);
}

/// <summary>
/// The result of the facade's own quote check on a cell (<see cref="AgreementQuoteCheck"/>, the C# twin of the accelerator engine's <c>check_quote</c>). The strings
/// ARE the engine's, so a cell shows the same words on both sides. <see cref="Unchecked"/> is every cell that has no quote (a <c>not-stated</c> cell, or a cell
/// whose quote has nothing left to check).
/// </summary>
public static class AgreementKeyTermQuoteChecks
{
    public const string Verified = AgreementQuoteCheck.Verified;

    public const string NotFound = AgreementQuoteCheck.NotFound;

    public const string Unchecked = AgreementQuoteCheck.Unchecked;
}

/// <summary>The identity of the Action behind a key-term extraction, returned on the result so a stored table says which prompt wrote it.</summary>
public static class AgreementKeyTermsAction
{
    /// <summary>
    /// The Action's name and version as its description and JPS <c>$version</c> carry them (<c>infra/dataverse/actions/agreement-key-terms.action.json</c>). Move it
    /// with the Action: a contract test pins the two together.
    /// </summary>
    public const string Version = "AGREEMENT-KEY-TERMS@v1";
}

/// <summary>
/// The bounds of a key-term extraction. A request over any of them is refused before any model call, never cut (a cut agreement or position would
/// answer a different question than the one asked). The cell bounds are the longest the model's answer may carry in each member; an answer over one is refused whole.
/// </summary>
public static class AgreementKeyTermsLimits
{
    /// <summary>The most characters of agreement text one call takes (the other Actions of this facade are bounded by their segmentation; a flat text needs its own bound).</summary>
    public const int MaxAgreementTextChars = 300_000;

    /// <summary>
    /// The most characters one call sends in all: the agreement text plus every column's label, capture, values and position text. Over it, or over
    /// <see cref="MaxAgreementTextChars"/>, the request is refused before any model call, never cut.
    /// </summary>
    public const int MaxTotalInputChars = 360_000;

    /// <summary>
    /// The most columns ONE call takes for ordinary (Latin-script) text: 10. See <see cref="MaxColumnsPerRunFor"/>, which is what the facade and a batching caller use.
    /// </summary>
    /// <remarks>
    /// <b>Why this number.</b> The Action runs with an output ceiling of 4000 tokens on a non-reasoning tier (<c>ActionRunner.MaxOutputTokensCeiling</c>); an answer cut at the
    /// ceiling is not valid JSON and the whole call is refused (closed: nothing is returned). No tokenizer is in the repository. For Latin-script text a token is about 4 characters,
    /// so the bound counts 4 characters per token of the model's raw JSON output, as the model WRITES it. The worst cell the Action's output schema allows, and the facade accepts, is
    /// <c>{"column_id":"(80 characters)","state":"needs-review","value":"(200)","quote":"(300)","clause":"(40)","rating":"YELLOW","note":"(160)"},</c> (the longest state and the longest
    /// rating are used, so the bound only errs high): 882 characters with its separator. The batch is the most such cells that keep the answer within 60 % of the ceiling (2400
    /// tokens, 9600 characters at 4 a token) with the <c>{"cells":[]}</c> wrapper (12 characters): 10 cells are 8832, 11 would be 9714. The other 40 % absorbs whitespace the model adds
    /// and an escaped quote. It also absorbs text that tokenizes worse than 4 characters a token: 10 worst cells are 8832 characters, which stay under the whole ceiling of 4000 tokens down to
    /// about 2.2 characters per token (8832 / 4000), and that covers number-heavy legal text (amounts, dates, clause references). A real cell is 100 to 250 characters.
    /// </remarks>
    public const int MaxColumnsPerRunLatin = 10;

    /// <summary>
    /// The most columns ONE call takes for text that is mostly outside the Latin scripts (CJK, Arabic, Cyrillic, Greek and the like): 2. It is task 021's bound, one token per CHARACTER,
    /// which holds for ordinary text in any script (a token never covers less than a character of such text): 2 worst cells plus the wrapper are 1776 characters, within the 2400-token
    /// (60 %) budget; 3 would be 2658.
    /// </summary>
    public const int MaxColumnsPerRunAnyScript = 2;

    /// <summary>
    /// The most columns ONE call takes for this agreement text (and so the most one <see cref="IAgreementAi.ExtractKeyTermsAsync"/> request carries; a request with more is refused before
    /// any model call). The facade does not batch: the caller sends a longer column list in batches of this size, one call each, and joins the cells (as the redline continuation does with
    /// <c>AgreementRedlineLimits.SummaryBatchSize</c>), using THIS method so its batches are the size the facade accepts.
    /// </summary>
    /// <remarks>
    /// The text is classified by its letters (<see cref="Rune.IsLetter"/>): when more than 5 % of them are above U+024F (past Latin Extended-B) the text is not read as Latin and the
    /// <see cref="MaxColumnsPerRunAnyScript"/> bound applies; otherwise <see cref="MaxColumnsPerRunLatin"/>. A text with no letters counts as Latin. A mixed text with a few quoted
    /// foreign words stays Latin; one that is mostly another script drops to 2.
    /// </remarks>
    public static int MaxColumnsPerRunFor(string agreementText)
    {
        return AgreementOutputBudget.IsMostlyBeyondLatin(agreementText) ? MaxColumnsPerRunAnyScript : MaxColumnsPerRunLatin;
    }

    /// <summary>The longest position text of one column.</summary>
    public const int MaxPositionTextChars = 4_000;

    /// <summary>The longest capture instruction of one column.</summary>
    public const int MaxCaptureChars = 600;

    /// <summary>The longest column label, column id, topic id and choice value.</summary>
    public const int MaxLabelChars = 80;

    /// <summary>The most values of one choice column.</summary>
    public const int MaxChoiceValues = 20;

    /// <summary>The longest value of a cell.</summary>
    public const int MaxValueChars = 200;

    /// <summary>The longest quote of a cell.</summary>
    public const int MaxQuoteChars = 300;

    /// <summary>The longest clause label of a cell (a section number, schedule or annex).</summary>
    public const int MaxClauseChars = 40;

    /// <summary>The longest note of a cell, the facade's own additions included.</summary>
    public const int MaxNoteChars = 160;
}

/// <summary>
/// The one script classifier the output-ceiling bounds of this facade's extractions share (key-term columns per run, obligation proposals per run). Moved out of
/// <see cref="AgreementKeyTermsLimits.MaxColumnsPerRunFor"/> unchanged so a second extraction does not copy it.
/// </summary>
internal static class AgreementOutputBudget
{
    /// <summary>
    /// True when more than 5 % of the text's letters (<see cref="Rune.IsLetter"/>) are above U+024F (past Latin Extended-B): the text is then not read as Latin and the
    /// one-token-per-character bound applies. A text with no letters counts as Latin.
    /// </summary>
    public static bool IsMostlyBeyondLatin(string agreementText)
    {
        ArgumentNullException.ThrowIfNull(agreementText);
        long letters = 0;
        long beyondLatin = 0;
        foreach (var rune in agreementText.EnumerateRunes())
        {
            if (Rune.IsLetter(rune))
            {
                letters++;
                if (rune.Value > 0x024F)
                {
                    beyondLatin++;
                }
            }
        }

        // More than 5 %: beyondLatin / letters > 1 / 20.
        return beyondLatin * 20 > letters;
    }
}

/// <summary>One column of a key-term extraction: what to take from the agreement, and how to show it.</summary>
public sealed record AgreementKeyTermColumn
{
    /// <summary>Kebab-case (<c>^[a-z0-9]+(-[a-z0-9]+)*$</c>), unique in the request. The answer is keyed by it.</summary>
    public required string Id { get; init; }

    /// <summary>The column heading; unique in the request (ignoring case).</summary>
    public required string Label { get; init; }

    /// <summary>What to take from the agreement, in one sentence, including how to normalise it.</summary>
    public required string Capture { get; init; }

    /// <summary>One of <see cref="AgreementKeyTermTypes"/>.</summary>
    public required string Type { get; init; }

    /// <summary>The allowed values, in display order: at least two and unique for a <see cref="AgreementKeyTermTypes.Choice"/> column, and null for any other type.</summary>
    public IReadOnlyList<string>? Values { get; init; }

    /// <summary>True when an agreement can have more than one value (the cell then lists each one that applies). Only a choice column may set it.</summary>
    public bool Multiple { get; init; }

    /// <summary>A catalogue topic id (<c>msa.liability-cap</c>); when set, the cell carries a rating. At most one column per topic.</summary>
    public string? Topic { get; init; }

    /// <summary>
    /// The caller's position for <see cref="Topic"/>, which the rating judges the agreement against. Only meaningful, and only accepted, when
    /// <see cref="Topic"/> is set; a topic column with no position is rated <see cref="AgreementKeyTermRatings.NotApplicable"/>.
    /// </summary>
    public string? PositionText { get; init; }

    /// <summary>One of <see cref="AgreementKeyTermCategories"/>, stated by the caller. Required; a personal-data category refuses the whole request.</summary>
    public required string Category { get; init; }
}

/// <summary>Input of <see cref="IAgreementAi.ExtractKeyTermsAsync"/>: one agreement's text and the columns to take from it.</summary>
public sealed record AgreementKeyTermsRequest
{
    /// <summary>The agreement's plain text, at most <see cref="AgreementKeyTermsLimits.MaxAgreementTextChars"/> characters.</summary>
    public required string AgreementText { get; init; }

    /// <summary>The columns, in the order the cells come back; at least one, at most <see cref="AgreementKeyTermsLimits.MaxColumnsPerRunFor"/>.</summary>
    public required IReadOnlyList<AgreementKeyTermColumn> Columns { get; init; }

    /// <summary>The model tier the caller runs this extraction on, passed on every run (FR-03).</summary>
    public required AiModelTier ModelTier { get; init; }

    public string? TenantId { get; init; }

    /// <summary>An identifier for log correlation (the run id). Never content.</summary>
    public Guid? SubjectId { get; init; }
}

/// <summary>
/// One cell, answering one requested column. Strings are empty, never null, when there is nothing to say; <paramref name="Rating"/> is null for a column with no topic.
/// </summary>
/// <param name="ColumnId">The column's id.</param>
/// <param name="State">One of <see cref="AgreementKeyTermStates"/>.</param>
/// <param name="Value">The normalised value (empty for <c>not-stated</c> and <c>needs-review</c>).</param>
/// <param name="Quote">Exact contiguous text from the provision that defines the term (empty for <c>not-stated</c>).</param>
/// <param name="Clause">
/// The clause label (a section number, schedule or annex). KNOWN LIMIT: the model writes it, and there is no segmentation of the agreement text to check it against, so
/// there is no closed clause list. The facade keeps it only when the quote verified AND the label occurs in the agreement text; anything else is cleared, with a note.
/// </param>
/// <param name="Rating">One of <see cref="AgreementKeyTermRatings"/> for a topic column; null otherwise.</param>
/// <param name="Note">A short note (what a rating rests on, why a cell needs review); empty when there is none.</param>
/// <param name="QuoteCheck">One of <see cref="AgreementKeyTermQuoteChecks"/>, set by the facade from <see cref="AgreementQuoteCheck"/>.</param>
public sealed record AgreementKeyTermCell(
    string ColumnId, string State, string Value, string Quote, string Clause, string? Rating, string Note, string QuoteCheck);

/// <summary>The answer: exactly one cell per requested column, in the request's order. Never partial: an incomplete or invalid answer is refused.</summary>
public sealed record AgreementKeyTermsResult
{
    public required IReadOnlyList<AgreementKeyTermCell> Cells { get; init; }

    /// <summary>The Action that wrote the cells (<see cref="AgreementKeyTermsAction.Version"/>).</summary>
    public required string ActionVersion { get; init; }
}
