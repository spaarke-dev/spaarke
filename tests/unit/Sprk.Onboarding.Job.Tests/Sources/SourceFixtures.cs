using System.Text;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Sources;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>Synthetic source files in memory. It counts the streams that are open, so a test can see that each was disposed.</summary>
internal sealed class InMemorySourceFiles : ISourceFiles
{
    public const string Location = "0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9/source/";

    private readonly SortedDictionary<string, byte[]> _files = new(StringComparer.Ordinal);

    public int OpenStreams { get; private set; }

    /// <summary>How many times a file was opened.</summary>
    public int Opened { get; private set; }

    /// <summary>Runs each time a file's stream is closed.</summary>
    public Action? OnClosed { get; set; }

    public InMemorySourceFiles Add(string name, string text) => Add(name, Encoding.UTF8.GetBytes(text));

    public InMemorySourceFiles Add(string name, byte[] content)
    {
        _files[Location + name] = content;
        return this;
    }

    public void Remove(string name) => _files.Remove(Location + name);

    public Task<IReadOnlyList<SourceFile>> ListAsync(string location, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SourceFile>>(
            [.. _files.Where(f => f.Key.StartsWith(location, StringComparison.Ordinal)).Select(f => new SourceFile(f.Key, f.Value.Length))]);

    public Task<Stream> OpenReadAsync(SourceFile file, CancellationToken ct)
    {
        OpenStreams++;
        Opened++;
        return Task.FromResult<Stream>(new Tracked(_files[file.Name], () =>
        {
            OpenStreams--;
            OnClosed?.Invoke();
        }));
    }

    private sealed class Tracked(byte[] content, Action closed) : MemoryStream(content, writable: false)
    {
        private bool _closed;

        protected override void Dispose(bool disposing)
        {
            if (!_closed)
            {
                _closed = true;
                closed();
            }

            base.Dispose(disposing);
        }
    }
}

internal static class SourceAdapterTestExtensions
{
    public const string SourceSystem = "sample-system";

    public static SourceReference Source(params (string Name, string Value)[] options) =>
        new(InMemorySourceFiles.Location, options.ToDictionary(o => o.Name, o => o.Value, StringComparer.Ordinal), SourceSystem);

    public static async Task<List<SourceRow>> RowsAsync(this ISourceAdapter adapter, string set, params (string Name, string Value)[] options)
    {
        var rows = new List<SourceRow>();
        await foreach (var row in adapter.StreamRowsAsync(Source(options), set, CancellationToken.None))
        {
            rows.Add(row);
        }

        return rows;
    }

    public static async Task<IReadOnlyList<SourceSet>> SetsAsync(this ISourceAdapter adapter, params (string Name, string Value)[] options) =>
        (await adapter.ReadSchemaAsync(Source(options), CancellationToken.None)).Sets;

    /// <summary>The row's values in the order of its columns.</summary>
    public static object?[] Cells(this SourceRow row) => [.. row.Values.Values];
}
