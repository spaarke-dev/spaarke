using FluentAssertions;
using Spaarke.Rules.Cli;
using Xunit;

namespace Spaarke.Rules.Cli.Tests;

/// <summary>The command line: exit code 2 for anything that is not a well-formed command (spec FR-10; task 200).</summary>
public sealed class UsageTests
{
    [Fact(DisplayName = "Usage: an unknown command exits 2, names the command on stderr and writes nothing to stdout")]
    public void UnknownCommand_ExitsTwo()
    {
        var run = Cli.Run("frobnicate", RepoContent.Root);

        run.Exit.Should().Be(ExitCodes.Usage);
        run.Err.Should().Contain("Unknown command 'frobnicate'");
        run.Out.Should().BeEmpty();
    }

    [Fact(DisplayName = "Usage: no arguments exits 2 and prints the usage")]
    public void NoArguments_ExitsTwo()
    {
        var run = Cli.Run();

        run.Exit.Should().Be(ExitCodes.Usage);
        run.Err.Should().Contain("Usage:");
    }

    [Theory(DisplayName = "Usage: --help is a success and prints the usage")]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    public void Help_ExitsZero(string argument)
    {
        var run = Cli.Run(argument);

        run.Exit.Should().Be(ExitCodes.Ok);
        run.Out.Should().Contain("validate").And.Contain("analyze").And.Contain("golden");
    }

    [Theory(DisplayName = "Usage: an unknown option exits 2 for every command")]
    [InlineData("validate")]
    [InlineData("analyze")]
    [InlineData("golden")]
    public void UnknownOption_ExitsTwo(string command)
    {
        var run = Cli.Run(command, RepoContent.Root, "--no-such-option");

        run.Exit.Should().Be(ExitCodes.Usage);
        run.Err.Should().Contain("Unknown option '--no-such-option'");
    }

    [Theory(DisplayName = "Usage: an option without its value exits 2")]
    [InlineData("validate", "--stage")]
    [InlineData("analyze", "--ip-filing-types")]
    public void OptionWithoutValue_ExitsTwo(string command, string option)
    {
        var run = Cli.Run(command, RepoContent.Root, option);

        run.Exit.Should().Be(ExitCodes.Usage);
        run.Err.Should().Contain("needs a value");
    }

    [Theory(DisplayName = "Usage: a stage other than load or publish exits 2")]
    [InlineData("validate")]
    [InlineData("analyze")]
    public void BadStage_ExitsTwo(string command)
    {
        var run = Cli.Run(command, RepoContent.Root, "--stage", "draft");

        run.Exit.Should().Be(ExitCodes.Usage);
        run.Err.Should().Contain("--stage must be 'load' or 'publish'");
    }

    [Fact(DisplayName = "Usage: two content folders exit 2")]
    public void TwoContentFolders_ExitsTwo()
    {
        var run = Cli.Run("validate", RepoContent.Root, RepoContent.Root);

        run.Exit.Should().Be(ExitCodes.Usage);
        run.Err.Should().Contain("Unexpected argument");
    }

    [Theory(DisplayName = "Usage: a content folder that does not exist exits 2, not 1")]
    [InlineData("validate")]
    [InlineData("analyze")]
    [InlineData("golden")]
    public void MissingContentFolder_ExitsTwo(string command)
    {
        var run = Cli.Run(command, Path.Combine(Path.GetTempPath(), "rules-cli-tests-no-such-folder"));

        run.Exit.Should().Be(ExitCodes.Usage);
        run.Err.Should().Contain("does not exist");
    }

    [Fact(DisplayName = "Usage: an analyze --ip-filing-types file that cannot be read exits 2")]
    public void UnreadableIpFile_ExitsTwo()
    {
        var run = Cli.Run("analyze", RepoContent.Root, "--ip-filing-types", Path.Combine(Path.GetTempPath(), "rules-cli-tests-no-such-file.json"));

        run.Exit.Should().Be(ExitCodes.Usage);
        run.Err.Should().Contain("--ip-filing-types");
    }
}
