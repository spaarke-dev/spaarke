namespace Sprk.Onboarding.Job.Stages.Validate.Checks;

/// <summary>
/// Finds the rows that stand on a circle: rows of the batch that are filed under each other, or one under itself. A row that is filed under such a
/// row, but not the other way round, is on none.
/// </summary>
/// <remarks>
/// <para>Tarjan's strongly connected components, without recursion: the time and the memory grow with the rows and the links, however long a chain
/// is.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="ParentCascade"/> and the spread of Secure, which follow links
/// down from a row they know. Extension: no row of a circle is known before. The two searches in
/// <c>Spaarke.Rules/Analysis</c> are private, work on small rule graphs, and the job does not use that project. Cost of doing nothing: rows that
/// no order can load are approved.</para>
/// </remarks>
internal static class FilingCircles
{
    /// <summary>The number of the circle of each row, from 1; 0 for a row on none. Null when there is no circle.</summary>
    /// <param name="rows">How many rows there are; they are numbered from 0.</param>
    /// <param name="links">The parent and the row of each lookup that files a row under another, in any order; whether the lookup waits for the
    /// second pass makes no difference.</param>
    public static int[]? Of(int rows, IReadOnlyCollection<(int Parent, int Row, bool IsLater)> links)
    {
        ArgumentNullException.ThrowIfNull(links);
        if (links.Count == 0)
        {
            return null;
        }

        // The rows under each row, one after the other: those of row r stand from first[r] on.
        var first = new int[rows + 1];
        foreach (var (parent, _, _) in links)
        {
            first[parent + 1]++;
        }

        for (var row = 0; row < rows; row++)
        {
            first[row + 1] += first[row];
        }

        var next = first.AsSpan(0, rows).ToArray();
        var under = new int[links.Count];
        foreach (var (parent, row, _) in links)
        {
            under[next[parent]++] = row;
        }

        first.AsSpan(0, rows).CopyTo(next); // from here on: the next link of a row to follow
        var circle = new int[rows];
        var circles = 0;
        var order = new int[rows]; // when a row was reached, from 1
        var low = new int[rows]; // the earliest row that is reached from it and not settled
        var isSettled = new bool[rows];
        var reached = 0;
        var open = new Stack<int>();
        var path = new Stack<int>();
        for (var start = 0; start < rows; start++)
        {
            if (order[start] != 0 || first[start] == first[start + 1])
            {
                continue; // a row with nothing under it is on no circle
            }

            Reach(start);
            while (path.TryPeek(out var row))
            {
                if (next[row] < first[row + 1])
                {
                    var below = under[next[row]++];
                    if (order[below] == 0)
                    {
                        Reach(below);
                    }
                    else if (!isSettled[below])
                    {
                        low[row] = Math.Min(low[row], order[below]);
                    }

                    continue;
                }

                path.Pop();
                if (path.TryPeek(out var above))
                {
                    low[above] = Math.Min(low[above], low[row]);
                }

                if (low[row] == order[row])
                {
                    Settle(row);
                }
            }
        }

        return circles == 0 ? null : circle;

        void Reach(int row)
        {
            order[row] = low[row] = ++reached;
            open.Push(row);
            path.Push(row);
        }

        // The rows opened since this one are filed under each other. One alone is a circle only when it is filed under itself.
        void Settle(int row)
        {
            var isCircle = open.Peek() != row || under.AsSpan(first[row], first[row + 1] - first[row]).Contains(row);
            circles += isCircle ? 1 : 0;
            int settled;
            do
            {
                settled = open.Pop();
                isSettled[settled] = true;
                circle[settled] = isCircle ? circles : 0;
            }
            while (settled != row);
        }
    }
}
