using System.Diagnostics;
using System.Text.RegularExpressions;
using OpenTelemetry;

namespace Sprk.Onboarding.Job.Sources;

/// <summary>
/// Takes the names of the customer's files out of a span before it is exported (ADR-015). The storage client writes the address of every
/// request into its span, and a source file keeps its own name in the container (<c>StagingPaths.SourcePrefix</c>).
/// </summary>
/// <remarks>
/// A text of the span that holds such a path is replaced whole, but for the batch: the address of a listing holds a file's name in its
/// marker too, in base64. It is the first processor of the job, so each exporter sees only what it leaves.
/// </remarks>
internal sealed partial class SourceFileRedaction : BaseProcessor<Activity>
{
    public override void OnEnd(Activity data)
    {
        List<KeyValuePair<string, string>>? changed = null;
        foreach (ref readonly var tag in data.EnumerateTagObjects())
        {
            if (Redacted(tag.Value?.ToString()) is { } text)
            {
                (changed ??= []).Add(new(tag.Key, text));
            }
        }

        foreach (var (key, text) in changed ?? [])
        {
            data.SetTag(key, text);
        }

        data.DisplayName = Redacted(data.DisplayName) ?? data.DisplayName;
        if (Redacted(data.StatusDescription) is { } description)
        {
            data.SetStatus(data.Status, description);
        }

        // An event, such as an exception's, cannot be changed once it is written, so its span is not exported.
        if (data.Events.Any(entry => entry.Tags.Any(tag => Redacted(tag.Value?.ToString()) is not null)))
        {
            data.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
        }
    }

    /// <summary>What is exported in place of <paramref name="text"/>, or null when it names no source file.</summary>
    private static string? Redacted(string? text) =>
        text is not null && SourcePath().Match(text) is { Success: true } path ? $"https://redacted/{path.Groups["batch"].Value}/source/redacted" : null;

    [GeneratedRegex("(?<batch>[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12})(/|%2F)source(/|%2F)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SourcePath();
}
