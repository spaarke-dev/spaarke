using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// The onboarding job's image is built from an allowlist: <c>Dockerfile.dockerignore</c> admits, and the Dockerfile copies, each path by
/// name. The solution build sees the whole repository, so a path that the project needs and the image lacks fails in the image build only.
/// This guard reads the job's project file and the projects it references, and asks for each path they need that the dockerignore admits it
/// and that a <c>COPY</c> before <c>dotnet publish</c> puts it at the same place below the working directory. The commit is one more thing the
/// context lacks: the workflow gives it to every build of the image, and the Dockerfile to the publish.
/// </summary>
/// <remarks>
/// A needed path is: each project's folder, each file item and import of a project file (a wildcard stands for one file of that form), and
/// each of <see cref="SharedFiles"/> beside or above a project. Limit: a path that holds an MSBuild property is reported, not followed.
/// </remarks>
public sealed class OnboardingJobImageContextGuardTests
{
    private const string Folder = "src/server/services/Sprk.Onboarding.Job/";

    /// <summary>What MSBuild, NuGet and the compiler take from a project's own folder or one above it.</summary>
    private static readonly string[] SharedFiles =
        ["global.json", ".editorconfig", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "nuget.config", "NuGet.config"];

    private static readonly HashSet<string> FileItems =
        ["ProjectReference", "Compile", "EmbeddedResource", "Content", "None", "AdditionalFiles", "Import"];

    // ---- the rule --------------------------------------------------------------------------------------------------------------

    /// <summary>Every path the build of <paramref name="project"/> needs and the image does not get, one line each.</summary>
    internal static List<string> Problems(string project, string dockerfile, string dockerignore, Func<string, string?> read)
    {
        var problems = new List<string>();
        var needed = new SortedSet<string>(StringComparer.Ordinal);
        AddNeeded(project, needed, problems, read);

        var (copies, root) = CopiesBeforePublish(dockerfile);
        foreach (var path in needed)
        {
            if (!IsAdmitted(path, dockerignore))
            {
                problems.Add($"{path}: Dockerfile.dockerignore does not admit it");
            }

            if (!copies.Any(copy => Lands(copy, path) == $"{root}/{path}"))
            {
                problems.Add($"{path}: no COPY of the Dockerfile puts it at {root}/{path} before 'dotnet publish'");
            }
        }

        return problems;
    }

    private static void AddNeeded(string project, SortedSet<string> needed, List<string> problems, Func<string, string?> read)
    {
        if (!needed.Add(project))
        {
            return;
        }

        if (read(project) is not { } text)
        {
            problems.Add($"{project}: a project file names it, and it does not exist");
            return;
        }

        var folder = project[..(project.LastIndexOf('/') + 1)];
        needed.Add(folder + "x/x.cs");
        for (var above = folder; ; above = above[..(above.TrimEnd('/').LastIndexOf('/') + 1)])
        {
            needed.UnionWith(SharedFiles.Select(name => above + name).Where(path => read(path) is not null));
            if (above.Length == 0)
            {
                break;
            }
        }

        foreach (var item in XDocument.Parse(text).Descendants().Where(element => FileItems.Contains(element.Name.LocalName)))
        {
            foreach (var include in ((string?)item.Attribute("Include") ?? (string?)item.Attribute("Project") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (include.Contains("$(", StringComparison.Ordinal))
                {
                    problems.Add($"{project}: the path '{include}' holds a property, which this guard cannot follow");
                }
                else if (item.Name.LocalName == "ProjectReference")
                {
                    AddNeeded(Resolve(folder, include), needed, problems, read);
                }
                else
                {
                    needed.Add(Resolve(folder, include).Replace("**", "x", StringComparison.Ordinal).Replace('*', 'x'));
                }
            }
        }
    }

    /// <summary><paramref name="path"/> against <paramref name="folder"/>, without <c>.</c> and <c>..</c>.</summary>
    private static string Resolve(string folder, string path)
    {
        var parts = new List<string>();
        foreach (var part in (folder + path.Replace('\\', '/')).Split('/', StringSplitOptions.RemoveEmptyEntries).Where(part => part != "."))
        {
            if (part == ".." && parts.Count > 0)
            {
                parts.RemoveAt(parts.Count - 1);
            }
            else
            {
                parts.Add(part);
            }
        }

        return string.Join('/', parts);
    }

    /// <summary>The copies from the build context in the stage that publishes, and that stage's working directory at the publish.</summary>
    private static (List<(string Source, string Target, bool IntoFolder)> Copies, string Root) CopiesBeforePublish(string dockerfile)
    {
        var copies = new List<(string, string, bool)>();
        var root = string.Empty;
        foreach (var instruction in D7EngineImageSourceGuardTests.ParseDockerfile(dockerfile))
        {
            switch (instruction.Keyword)
            {
                case "FROM":
                    copies.Clear();
                    root = string.Empty;
                    break;
                case "WORKDIR":
                    root = InImage(root, instruction.Args[0]);
                    break;
                case "RUN" when string.Join(' ', instruction.Args).Contains("dotnet publish", StringComparison.Ordinal):
                    return (copies, root);
                case "COPY" when !instruction.Flags.Any(flag => flag.StartsWith("--from", StringComparison.Ordinal)):
                    var target = instruction.Args[^1];
                    copies.AddRange(instruction.Args.SkipLast(1).Select(source =>
                        (Resolve(string.Empty, source), InImage(root, target), target.EndsWith('/') || target == "." || instruction.Args.Count > 2)));
                    break;
            }
        }

        return ([], root); // nothing is published
    }

    private static string InImage(string root, string path) => "/" + Resolve(path.StartsWith('/') ? string.Empty : root + "/", path);

    /// <summary>Where <paramref name="copy"/> puts the file <paramref name="path"/>, or null when it does not take it.</summary>
    private static string? Lands((string Source, string Target, bool IntoFolder) copy, string path)
    {
        if (copy.Source.Length == 0 || path.StartsWith(copy.Source + "/", StringComparison.Ordinal))
        {
            return $"{copy.Target.TrimEnd('/')}/{path[copy.Source.Length..].TrimStart('/')}";
        }

        return !Glob(copy.Source).IsMatch(path) ? null : copy.IntoFolder ? $"{copy.Target.TrimEnd('/')}/{path[(path.LastIndexOf('/') + 1)..]}" : copy.Target;
    }

    /// <summary>Docker's rule: the last pattern that matches the path or a folder above it decides, and <c>!</c> admits.</summary>
    private static bool IsAdmitted(string path, string dockerignore)
    {
        var parts = path.Split('/');
        var paths = Enumerable.Range(1, parts.Length).Select(count => string.Join('/', parts.Take(count))).ToList();
        var last = dockerignore.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0 && line[0] != '#')
            .LastOrDefault(line => paths.Exists(Glob(line.TrimStart('!').Trim('/')).IsMatch));
        return last is null || last[0] == '!';
    }

    private static Regex Glob(string pattern) => new(
        "^" + Regex.Escape(pattern).Replace(@"\*\*/", "(.*/)?", StringComparison.Ordinal).Replace(@"\*\*", ".*", StringComparison.Ordinal)
            .Replace(@"\*", "[^/]*", StringComparison.Ordinal).Replace(@"\?", "[^/]", StringComparison.Ordinal) + @"\z",
        RegexOptions.CultureInvariant);

    // ---- the repository --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OnboardingJobImage_GetsEveryPathItsProjectNeeds()
    {
        static string? Read(string path) => Path.Combine(SourceScan.RepoRoot, path) is var file && File.Exists(file) ? File.ReadAllText(file) : null;

        var problems = Problems($"{Folder}Sprk.Onboarding.Job.csproj", Read($"{Folder}Dockerfile")!, Read($"{Folder}Dockerfile.dockerignore")!, Read);

        Assert.True(problems.Count == 0,
            "The onboarding job's image build lacks a path its project needs. Name the path in a COPY of the Dockerfile and in Dockerfile.dockerignore beside it:\n" + string.Join('\n', problems));
    }

    [Fact]
    public void OnboardingJobImage_IsToldItsCommit()
    {
        var problems = RevisionProblems(
            File.ReadAllText(Path.Combine(SourceScan.RepoRoot, Folder, "Dockerfile")),
            File.ReadAllText(Path.Combine(SourceScan.RepoRoot, ".github/workflows/build-onboarding-job-image.yml")));

        Assert.True(problems.Count == 0, "The onboarding job would not know its own commit, and a load refuses without it:\n" + string.Join('\n', problems));
    }

    /// <summary>Why the published job would not carry the commit: the publish does not take the build argument, or a build step does not give it.</summary>
    internal static List<string> RevisionProblems(string dockerfile, string workflow)
    {
        var problems = new List<string>();
        var declared = false;
        var published = false;
        foreach (var instruction in D7EngineImageSourceGuardTests.ParseDockerfile(dockerfile))
        {
            var text = string.Join(' ', instruction.Args);
            if (instruction.Keyword == "FROM")
            {
                declared = false;
            }
            else if (instruction.Keyword == "ARG")
            {
                declared |= text.Split('=')[0] == "SOURCE_REVISION";
            }
            else if (instruction.Keyword == "RUN" && text.Contains("dotnet publish", StringComparison.Ordinal))
            {
                published |= declared && Regex.IsMatch(text, @"-p:SourceRevisionId=""?\$\{?SOURCE_REVISION\}?""?(?:\s|\z)");
            }
        }

        if (!published)
        {
            problems.Add("Dockerfile: 'dotnet publish' does not set SourceRevisionId from an ARG SOURCE_REVISION of its own stage");
        }

        var builds = Regex.Split(workflow.ReplaceLineEndings("\n"), @"\n(?=\s*- )").Where(step => step.Contains("docker/build-push-action@", StringComparison.Ordinal)).ToList();
        if (builds.Count == 0)
        {
            problems.Add("workflow: no step builds the image");
        }

        problems.AddRange(builds.Where(step => !Regex.IsMatch(step, @"\n\s*build-args:\s*SOURCE_REVISION=\$\{\{ github\.sha \}\}\s*(?:\n|\z)"))
            .Select(step => $"workflow: the step '{step.Trim().Split('\n')[0]}' does not give SOURCE_REVISION"));
        return problems;
    }

    // ---- controls --------------------------------------------------------------------------------------------------------------

    private const string ToldDockerfile = "FROM sdk AS build\nARG SOURCE_REVISION=\nRUN dotnet publish x.csproj -p:SourceRevisionId=\"${SOURCE_REVISION}\" -o /out\nFROM runtime\n";

    private const string ToldWorkflow = "steps:\n  - name: Checkout\n    uses: actions/checkout@v6\n\n  - name: Build\n    uses: docker/build-push-action@v6\n    with:\n      push: false\n"
        + "      build-args: SOURCE_REVISION=${{ github.sha }}\n\n  - name: Push\n    uses: docker/build-push-action@v6\n    with:\n      build-args: SOURCE_REVISION=${{ github.sha }}\n      push: true\n";

    [Fact]
    public void Control_AnImageThatIsToldItsCommit_IsNoProblem() => Assert.Empty(RevisionProblems(ToldDockerfile, ToldWorkflow));

    [Theory]
    [InlineData("ARG SOURCE_REVISION=\n", "")]
    [InlineData("ARG SOURCE_REVISION=\n", "ARG SOURCE_REVISION=\nFROM sdk\n")]
    [InlineData("ARG SOURCE_REVISION=", "ARG REVISION=")]
    [InlineData(" -p:SourceRevisionId=\"${SOURCE_REVISION}\"", "")]
    [InlineData("${SOURCE_REVISION}", "${OTHER}")]
    public void Control_APublishWithoutTheCommit_IsAProblem(string text, string replacement) =>
        Assert.Single(RevisionProblems(ToldDockerfile.Replace(text, replacement, StringComparison.Ordinal), ToldWorkflow));

    [Theory]
    [InlineData("      push: false\n      build-args: SOURCE_REVISION=${{ github.sha }}\n", "      push: false\n", "Build")]
    [InlineData("      build-args: SOURCE_REVISION=${{ github.sha }}\n      push: true\n", "      push: true\n", "Push")]
    [InlineData("github.sha }}\n      push: true", "github.ref }}\n      push: true", "Push")]
    public void Control_ABuildStepWithoutTheCommit_IsAProblem(string text, string replacement, string step) =>
        Assert.Contains($"'- name: {step}'", Assert.Single(RevisionProblems(ToldDockerfile, ToldWorkflow.Replace(text, replacement, StringComparison.Ordinal))), StringComparison.Ordinal);

    private const string SampleProject = "svc/Job/Job.csproj";

    private const string SampleDockerfile = """
        FROM sdk AS build
        WORKDIR /src
        COPY global.json Directory.Build.props ./
        COPY svc/Job/Job.csproj svc/Job/
        COPY shared/One.cs shared/
        COPY lib/ lib/
        COPY svc/Job/ svc/Job/
        RUN dotnet publish svc/Job/Job.csproj -o /out
        FROM runtime
        COPY --from=build /out/ /app/
        """;

    private const string SampleDockerignore = "# allowlist\n*\n!global.json\n!Directory.Build.props\n!shared/One.cs\n!lib/**\n!svc/Job\n**/bin\n**/obj\n";

    private static readonly Dictionary<string, string> SampleFiles = new(StringComparer.Ordinal)
    {
        ["global.json"] = "{}",
        ["Directory.Build.props"] = "<Project />",
        [SampleProject] = """
            <Project Sdk="Microsoft.NET.Sdk"><ItemGroup>
              <PackageReference Include="Some.Package" Version="1.0.0" />
              <ProjectReference Include="..\..\lib\A\A.csproj" />
              <Compile Include="..\..\shared\One.cs" Link="Shared\One.cs" />
              <EmbeddedResource Include="Schema\*.json" />
              <Content Include="Templates\**" />
            </ItemGroup></Project>
            """,
        ["lib/A/A.csproj"] = """<Project><ItemGroup><ProjectReference Include="../B/B.csproj" /></ItemGroup></Project>""",
        ["lib/B/B.csproj"] = "<Project />",
    };

    private static List<string> SampleProblems(string dockerfile = SampleDockerfile, string dockerignore = SampleDockerignore, (string Path, string Text)? file = null)
    {
        var files = new Dictionary<string, string>(SampleFiles, StringComparer.Ordinal);
        if (file is { } other)
        {
            files[other.Path] = other.Text;
        }

        return Problems(SampleProject, dockerfile, dockerignore, files.GetValueOrDefault);
    }

    [Theory]
    [InlineData("COPY lib/ lib/", "COPY lib/ lib/")]
    [InlineData("COPY lib/ lib/", "COPY lib /src/lib")]
    [InlineData("COPY lib/ lib/", "COPY lib/A lib/A\nCOPY [\"lib/B/\", \"./lib/B/\"]")]
    [InlineData("COPY shared/One.cs shared/", "COPY shared/*.cs shared/")]
    [InlineData("COPY shared/One.cs shared/", "COPY shared/One.cs shared/One.cs")]
    [InlineData("COPY lib/ lib/", "COPY . .")]
    public void Control_ImageThatGetsEveryPath_IsNoProblem(string text, string replacement) =>
        Assert.Empty(SampleProblems(SampleDockerfile.Replace(text, replacement, StringComparison.Ordinal)));

    [Theory]
    [InlineData("COPY shared/One.cs shared/\n", "", "shared/One.cs")] // a linked file
    [InlineData("COPY shared/One.cs shared/\n", "COPY shared/One.cs other/\n", "shared/One.cs")]
    [InlineData("COPY lib/ lib/\n", "COPY lib/A/ lib/A/\n", "lib/B/B.csproj")] // a reference of a reference
    [InlineData("COPY lib/ lib/\n", "COPY lib/ ./\n", "lib/A/A.csproj")]
    [InlineData("COPY lib/ lib/\n", "COPY --from=other lib/ lib/\n", "lib/A/A.csproj")]
    [InlineData("COPY svc/Job/ svc/Job/\n", "", "svc/Job/Schema/x.json")]
    [InlineData("COPY svc/Job/ svc/Job/\nRUN dotnet publish svc/Job/Job.csproj -o /out\n", "RUN dotnet publish svc/Job/Job.csproj -o /out\nCOPY svc/Job/ svc/Job/\n", "svc/Job/x/x.cs")]
    [InlineData("COPY global.json Directory.Build.props ./", "COPY global.json ./", "Directory.Build.props")]
    [InlineData("RUN dotnet publish", "RUN dotnet build", "lib/A/A.csproj")]
    public void Control_PathThatNoCopyBrings_IsAProblem(string text, string replacement, string path)
    {
        var dockerfile = SampleDockerfile.ReplaceLineEndings("\n");
        Assert.Contains(text, dockerfile, StringComparison.Ordinal);

        Assert.Contains(SampleProblems(dockerfile.Replace(text, replacement, StringComparison.Ordinal)), problem => problem.StartsWith($"{path}: no COPY", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("!shared/One.cs\n", "", "shared/One.cs")]
    [InlineData("!shared/One.cs\n", "!shared/Two.cs\n", "shared/One.cs")]
    [InlineData("!lib/**\n", "!lib/A/**\n", "lib/B/B.csproj")]
    [InlineData("**/obj\n", "**/obj\n**/*.json\n", "svc/Job/Schema/x.json")] // an embedded file of the project itself
    [InlineData("**/obj\n", "**/obj\nsvc/Job/Templates\n", "svc/Job/Templates/x")]
    [InlineData("!Directory.Build.props\n", "", "Directory.Build.props")]
    public void Control_PathTheDockerignoreKeepsOut_IsAProblem(string text, string replacement, string path) =>
        Assert.Contains(
            $"{path}: Dockerfile.dockerignore does not admit it",
            SampleProblems(dockerignore: SampleDockerignore.Replace(text, replacement, StringComparison.Ordinal)));

    [Fact]
    public void Control_ProjectThatCannotBeFollowed_IsAProblem()
    {
        Assert.Contains(SampleProblems(file: ("lib/B/B.csproj", """<Project><Import Project="$(Root)x.props" /></Project>""")), problem => problem.Contains("holds a property", StringComparison.Ordinal));
        Assert.Contains(SampleProblems(file: ("lib/B/B.csproj", """<Project><ItemGroup><ProjectReference Include="..\C\C.csproj" /></ItemGroup></Project>""")), problem => problem.StartsWith("lib/C/C.csproj: a project file names it", StringComparison.Ordinal));
        Assert.Contains(SampleProblems(file: ("Directory.Packages.props", "<Project />")), problem => problem.StartsWith("Directory.Packages.props:", StringComparison.Ordinal));
    }
}
