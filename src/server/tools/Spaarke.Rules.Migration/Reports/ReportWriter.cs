using System.Text;

namespace Spaarke.Rules.Migration.Reports;

/// <summary>
/// Writes a report as UTF-8 without a byte-order mark and with LF line endings, whatever the host
/// platform, so two runs (or two machines) give byte-identical files.
/// </summary>
public static class ReportWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>The exact bytes a report is written as.</summary>
    public static byte[] Bytes(string content) => Utf8NoBom.GetBytes(content.Replace("\r\n", "\n"));

    public static void Write(string folder, string fileName, string content)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, fileName), Bytes(content));
    }
}
