using FluentAssertions;
using Spaarke.Rules.Migration.Stage;
using Xunit;

namespace Spaarke.Rules.Migration.Tests.Stage;

/// <summary>Task 606b: the committed content is what the stage backfill gives (the staleness guard; a <c>migrate</c> run drops the stage, so run <c>backfill-stage</c> after it).</summary>
public sealed class StageBackfillCommittedContentTests
{
    [Fact(DisplayName = "Repository (task 606b): the committed rule files and stage-backfill.json are what the backfill gives from the committed classification.json (a migrate run drops the stage: run backfill-stage after it)")]
    public void TheCommittedContentIsBackfilled()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Spaarke.sln")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull("the repository root is above the test output");
        var content = Path.Combine(directory!.FullName, "content", "docketing");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exit = Program.Run(["backfill-stage", "--check", "--content", content], stdout, stderr);

        exit.Should().Be(ExitCodes.Ok, stdout + stderr.ToString());
        stdout.ToString().Should().MatchRegex(@"Stage set: [1-9][\d,]*\.", "the committed content carries stages");
    }
}
