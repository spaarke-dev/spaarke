using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Extract;

namespace Sprk.Onboarding.Job.Stages.Profile;

/// <summary>
/// The section <c>generic</c>: what can be said of any source without knowing it. Per source set the number of rows and of unreadable rows,
/// and per column how many rows have no value, that share, and the distinct values with their counts.
/// </summary>
/// <remarks>
/// One pass over the rows. Per column it holds at most <see cref="OnboardingJobOptions.ProfileDistinctValues"/> values of at most
/// <see cref="MaxValueLength"/> characters; <c>moreValues</c> is true when the column has a value that is not listed. The listed values are
/// then the first ones found, not the most frequent ones.
/// </remarks>
public sealed class GenericProfileContributor(ExtractReader extracts, IOptions<OnboardingJobOptions> options) : IProfileContributor
{
    /// <summary>A longer value is free text and is not listed.</summary>
    internal const int MaxValueLength = 200;

    public string SectionName => "generic";

    public async Task<JsonObject> ProfileAsync(Guid batchId, CancellationToken ct)
    {
        var extract = await extracts.ReadSummaryAsync(batchId, ct).ConfigureAwait(false) ?? throw new StageRefusedException(StageCodes.ExtractSummaryMissing);
        var sets = new JsonArray();
        foreach (var set in extract.Sets)
        {
            var columns = set.Columns.Select(name => new Column(name, options.Value.ProfileDistinctValues)).ToList();
            await foreach (var row in extracts.ReadRowsAsync(batchId, extract, set, ct).ConfigureAwait(false))
            {
                foreach (var column in columns)
                {
                    column.Add(row.Values.GetValueOrDefault(column.Name));
                }
            }

            sets.Add(new JsonObject
            {
                ["key"] = set.Key,
                ["name"] = set.Name,
                ["rows"] = set.Rows,
                ["errors"] = set.Errors,
                ["columns"] = new JsonArray([.. columns.Select(column => column.ToJson(set.Rows))]),
            });
        }

        return new JsonObject { ["sets"] = sets };
    }

    private sealed class Column(string name, int maxValues)
    {
        private readonly Dictionary<string, long> _values = new(StringComparer.Ordinal);
        private long _nulls;
        private bool _more;

        public string Name { get; } = name;

        public void Add(object? value)
        {
            if (value is null)
            {
                _nulls++;
                return;
            }

            var text = Convert.ToString(value, CultureInfo.InvariantCulture)!;
            if (_values.TryGetValue(text, out var count))
            {
                _values[text] = count + 1;
            }
            else if (_values.Count < maxValues && text.Length <= MaxValueLength)
            {
                _values.Add(text, 1);
            }
            else
            {
                _more = true;
            }
        }

        public JsonObject ToJson(long rows) => new()
        {
            ["name"] = Name,
            ["nulls"] = _nulls,
            ["nullRate"] = rows == 0 ? null : Math.Round((decimal)_nulls / rows, 4),
            ["moreValues"] = _more,
            ["values"] = new JsonArray(
            [
                .. _values.OrderByDescending(value => value.Value).ThenBy(value => value.Key, StringComparer.Ordinal)
                    .Select(value => new JsonObject { ["value"] = value.Key, ["count"] = value.Value }),
            ]),
        };
    }
}
