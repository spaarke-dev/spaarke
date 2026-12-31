using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Every <c>.eml</c> in the BFF is loaded with <c>EmailParsing.MimeOptions</c>, so all readers see the same parts, and HTML tags
/// are removed with <c>EmailParsing.ReplaceTags</c>, which reads the text once.
/// </summary>
/// <remarks>
/// <para><b>Crude by design</b>: one regular expression over each file's text. A tag pattern built from pieces is not seen.</para>
/// <para><b>Enforced by:</b> this class. MAINTAIN-class structural fitness function (<c>tests/CLAUDE.md</c>).</para>
/// </remarks>
public sealed class EmailReadingGuardTests
{
    private static readonly string BffRoot = Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api");

    private static readonly Regex LoadWithoutOptions = new(
        @"(?<!cref="")\b(?:MimeMessage|MimeEntity)\.Load(?:Async)?\((?!\s*(?:\w+\.)*EmailParsing\.MimeOptions\b)|\bnew MimeParser\(", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TagPattern = new(@"""[^""\r\n]*<[^""\r\n]*\[\^>\][+*]>", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Files that had a tag pattern before this guard. Take a file out when its pattern goes.</summary>
    private static readonly string[] TagPatternBaseline =
        [
            "Services/Ai/Delivery/EmailTemplateService.cs", "Services/Ai/Export/DocxExportService.cs",
            "Services/Ai/Handlers/DocumentSearchHandler.cs", "Services/Rules/Intake/OfficeNotice/OfficeNoticePatterns.cs",
        ];

    private static IEnumerable<string> FilesWith(Regex pattern) =>
        Directory.EnumerateDirectories(BffRoot)
            .Where(folder => Path.GetFileName(folder) is not ("bin" or "obj"))
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
            .Where(file => pattern.IsMatch(File.ReadAllText(file)))
            .Select(file => Path.GetRelativePath(BffRoot, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal);

    [Fact(DisplayName = "Every .eml is loaded with EmailParsing.MimeOptions")]
    public void RealTree_EveryLoadHasTheOptions() => Assert.Empty(FilesWith(LoadWithoutOptions));

    [Fact(DisplayName = "HTML tags are removed with EmailParsing.ReplaceTags")]
    public void RealTree_NoNewTagPattern() => Assert.Equal(TagPatternBaseline, FilesWith(TagPattern));

    [Theory(DisplayName = "Control (must fire): a load without the options")]
    [InlineData("var m = MimeMessage.Load(stream);")]
    [InlineData("await MimeMessage.LoadAsync(stream, ct)")]
    [InlineData("MimeMessage.Load(ParserOptions.Default, stream)")]
    [InlineData("MimeMessage.LoadAsync(MimeOptions, stream, ct)")]
    [InlineData("MimeEntity.Load(stream)")]
    [InlineData("new MimeParser(stream, MimeFormat.Entity)")]
    public void Control_LoadFires(string sample) => Assert.Matches(LoadWithoutOptions, sample);

    [Theory(DisplayName = "Control (must not fire): a load with the options, a doc reference")]
    [InlineData("MimeMessage.Load(EmailParsing.MimeOptions, eml, ct)")]
    [InlineData("await MimeMessage.LoadAsync(Email.EmailParsing.MimeOptions, stream, ct)")]
    [InlineData("<see cref=\"MimeMessage.Load(ParserOptions, Stream, CancellationToken)\"/>")]
    public void Control_LoadDoesNotFire(string sample) => Assert.DoesNotMatch(LoadWithoutOptions, sample);

    [Theory(DisplayName = "Control (must fire): a tag pattern")]
    [InlineData("Regex.Replace(html, \"<[^>]+>\", \" \")")]
    [InlineData("[GeneratedRegex(@\"<[^>]*>\")]")]
    [InlineData("Regex.Replace(text, @\"</?(p|div)[^>]*>\", \"\\n\")")]
    public void Control_TagPatternFires(string sample) => Assert.Matches(TagPattern, sample);

    [Theory(DisplayName = "Control (must not fire): a bounded pattern, other markup")]
    [InlineData("[GeneratedRegex(\"<[^>]{1,40}>\")]")]
    [InlineData("Regex.Replace(text, @\"<br\\s*/?>\", \"\\n\")")]
    public void Control_TagPatternDoesNotFire(string sample) => Assert.DoesNotMatch(TagPattern, sample);
}
