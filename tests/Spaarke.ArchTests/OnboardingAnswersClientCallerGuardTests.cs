using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 034: the closed list of the files that name the onboarding job's clients of the BFF's answer routes
/// (<c>OwnerAnswersClient</c>, <c>PersonAnswersClient</c>, <c>BatchAnswersClient</c>). A client asks with the job identity's token, so a new
/// caller is listed here before it asks anything.
/// </summary>
/// <remarks>
/// <para><b>Signal and limits.</b> A source scan of <c>src/server/**</c> code text (line comments removed) for the three type names, and for a
/// <c>global using</c> that names one. Not seen: reflection, a using that a project file declares, and a request sent to a route without a
/// client. Enforced by: this guard (ArchTests in CI and the Stop hook), with a must-fire and a must-not-fire control.</para>
/// </remarks>
public class OnboardingAnswersClientCallerGuardTests
{
    private const string Users = "src/server/services/Sprk.Onboarding.Job/Mapping/Users/";
    private const string Validate = "src/server/services/Sprk.Onboarding.Job/Stages/Validate/";

    /// <summary>Each file that names a client, with the clients it names in ordinal order.</summary>
    internal static readonly IReadOnlyDictionary<string, string> Callers = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // The clients.
        [Users + "BatchAnswersClient.cs"] = "BatchAnswersClient",
        [Users + "OwnerAnswersClient.cs"] = "BatchAnswersClient OwnerAnswersClient",
        [Users + "PersonAnswersClient.cs"] = "BatchAnswersClient PersonAnswersClient",
        // Their registration.
        [Users + "UsersServiceCollectionExtensions.cs"] = "OwnerAnswersClient PersonAnswersClient",
        // Who asks.
        [Validate + "OwnerStep.cs"] = "OwnerAnswersClient",
        [Validate + "OwnerAnswers.cs"] = "OwnerAnswersClient", // the owners of the loaded rows, once for all checks of a run
        [Validate + "Checks/PeopleCheck.cs"] = "PersonAnswersClient", // the people the loaded rows name
        [Validate + "Dedupe/MatchConfirmations.cs"] = "PersonAnswersClient", // which pairs of the batch a person confirmed; no question about a person
        [Users + "UnresolvedUsersCheck.cs"] = "PersonAnswersClient",
        [Users + "UsersMapResolver.cs"] = "PersonAnswersClient",
    };

    private const string Clients = @"(?:OwnerAnswersClient|PersonAnswersClient|BatchAnswersClient)";

    private static readonly Regex NamesAClient = new($@"\b{Clients}\b", RegexOptions.CultureInvariant);

    private static readonly Regex GlobalUsing = new($@"\bglobal\s+using\b[^;]*\b{Clients}\b", RegexOptions.CultureInvariant);

    /// <summary>The problems in <paramref name="code"/> (repository path to comment-free code).</summary>
    internal static List<string> Problems(IReadOnlyDictionary<string, string> code)
    {
        var problems = new List<string>();
        foreach (var (path, text) in code)
        {
            if (GlobalUsing.IsMatch(text))
                problems.Add($"{path} names an answers client in a global using");
            var named = string.Join(" ", NamesAClient.Matches(text).Select(m => m.Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
            if (named.Length > 0 && (!Callers.TryGetValue(path, out var listed) || listed != named))
                problems.Add($"{path} names [{named}], which is not what is listed for it");
        }

        return problems;
    }

    [Fact(DisplayName = "Task 034: only the listed files name the job's clients of the BFF's answer routes")]
    public void OnlyTheListedFiles_NameAnAnswersClient()
    {
        var code = SourceScan.ServerSourceFiles().ToDictionary(
            f => SourceScan.Relative(f).Replace('\\', '/'), f => SourceScan.CodeText(SourceScan.ReadLines(f)), StringComparer.Ordinal);

        var problems = Problems(code);

        Assert.True(problems.Count == 0, "A new caller of the BFF's answer routes is a deliberate entry of Callers:\n  " + string.Join("\n  ", problems));
        foreach (var caller in Callers.Keys)
        {
            Assert.True(code.TryGetValue(caller, out var text) && NamesAClient.IsMatch(text), $"{caller} no longer names a client (update Callers)");
        }
    }

    private static List<string> Of(string path, string source) =>
        Problems(new Dictionary<string, string> { [path] = SourceScan.CodeText(source.Split('\n')) });

    [Theory(DisplayName = "Task 034 guard control (must fire): a file that is not listed, a client that is not listed for its file, a global using")]
    [InlineData("Stages/Load/NewStage.cs", "public sealed class NewStage(OwnerAnswersClient owners);")]
    [InlineData("Stages/Load/NewStage.cs", "var people = services.GetRequiredService<PersonAnswersClient>();")]
    [InlineData("Stages/Load/NewClient.cs", "public sealed class NewClient() : BatchAnswersClient<Q, R, A>(http, credential, options, time, logger);")]
    [InlineData("Stages/Validate/OwnerStep.cs", "public sealed class OwnerStep(OwnerAnswersClient owners, PersonAnswersClient people);")]
    [InlineData("Stages/Validate/OwnerStep.cs", "global using Owners = Sprk.Onboarding.Job.Mapping.Users.OwnerAnswersClient;")]
    public void Control_AnotherCaller_IsFound(string file, string source) =>
        Assert.NotEmpty(Of("src/server/services/Sprk.Onboarding.Job/" + file, source));

    [Theory(DisplayName = "Task 034 guard control (must not fire): a listed caller, a comment, and the types that are not clients")]
    [InlineData("Stages/Validate/OwnerStep.cs", "public sealed class OwnerStep(OwnerAnswersClient owners);")]
    [InlineData("Mapping/Users/UsersMapResolver.cs", "public sealed class UsersMapResolver(PersonAnswersClient people);")]
    [InlineData("Stages/Load/NewStage.cs", "/// <see cref=\"OwnerAnswersClient\"/> asks. // BatchAnswersClient")]
    [InlineData("Stages/Load/NewStage.cs", "OwnerAnswersResult result; var team = OwnerAnswersContract.ReadFallbackTeam(response, use);")]
    public void Control_OtherUses_AreNotFound(string file, string source) =>
        Assert.Empty(Of("src/server/services/Sprk.Onboarding.Job/" + file, source));
}
