using GitHubDiscordPresence.Activity;
using GitHubDiscordPresence.GitHub;
using GitHubDiscordPresence.Presence;

namespace GitHubDiscordPresence.Tests;

public class LanguageIconTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-19T20:00:00Z");
    private readonly PresenceComposer _composer = new("me", "https://images.example/private.png", new PresenceIcons("https://icons.example/"));

    private PresenceCard Main(bool isPublic, string? language)
    {
        var push = Events.Push("1", "me/pspsps", isPublic, "2026-12-19T19:00:00Z", 10) with { Language = language };
        return _composer.Compose(ActivitySummarizer.Summarize([push], new Dictionary<long, IReadOnlyCollection<string>?> { [10] = ["a"] }, Now), Now)[0];
    }

    [Fact]
    public void A_public_repository_shows_its_main_language()
    {
        var card = Main(true, "C#");

        Assert.Equal("https://icons.example/lang-csharp.png", card.SmallImageUrl);
        Assert.Equal("Repo: mostly C#", card.SmallText);
    }

    [Fact]
    public void A_private_repository_unknown_language_or_none_shows_no_icon()
    {
        Assert.Null(Main(false, "C#").SmallImageUrl);
        Assert.Null(Main(true, "COBOL").SmallImageUrl);
        Assert.Null(Main(true, null).SmallText);
    }

    [Fact]
    public void Every_language_icon_is_one_the_renderer_makes()
    {
        string[] languages = ["C#", "TypeScript", "JavaScript", "Rust", "Shell", "Python", "Go", "C++", "C", "Java", "Kotlin",
            "Swift", "Ruby", "PHP", "Lua", "PowerShell", "HTML", "CSS", "Dockerfile", "Dart", "PLpgSQL"];
        var render = File.ReadAllText(Path.Combine(Repo(), "assets", "icons", "render.mjs"));

        Assert.All(languages, l => Assert.Contains($"'{PresenceComposer.LanguageIcon(l)}':", render));
    }

    private static string Repo()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "GitHubDiscordPresence.slnx")))
            root = Path.GetDirectoryName(root)!;
        return root;
    }
}

public class ChangeLanguageTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-19T20:00:00Z");

    [Fact]
    public void The_language_with_the_most_changed_lines_wins_and_unlisted_files_dont_count()
    {
        Assert.Equal("TypeScript", ChangeLanguage.Of([new("a.ts", 30), new("b.tsx", 20), new("c.cs", 45), new("README.md", 500)]));
        Assert.Equal("Dockerfile", ChangeLanguage.Of([new("deploy/Dockerfile", 3), new("x.yml", 9)]));
        Assert.Equal("C++", ChangeLanguage.Of([new("src/Engine.CPP", 1)]));
        Assert.Null(ChangeLanguage.Of([new("values.yaml", 10), new("notes.md", 4)]));
        Assert.Null(ChangeLanguage.Of([]));
    }

    [Fact]
    public void Commit_and_pull_request_cards_show_their_own_language_and_fall_back_to_the_repositorys()
    {
        var composer = new PresenceComposer("me", "https://images.example/private.png", new PresenceIcons("https://icons.example/"));
        var events = new[]
        {
            GitHubEvent.MergedPullRequest("me/tools", true, null, 12, Now.AddMinutes(-20), "C#"),
            Events.Push("2", "me/tools", true, "2026-12-19T19:00:00Z", 20) with { Language = "C#" },
            Events.Push("1", "me/other", true, "2026-12-19T18:00:00Z", 10) with { Language = "Go" },
        };
        var commits = new Dictionary<long, IReadOnlyCollection<string>?> { [20] = ["a", "b"], [10] = ["c"] };
        var summary = ActivitySummarizer.Summarize(events, commits, Now);

        var cards = composer.Compose(summary, Now, new ChangeLanguages("Rust", null));

        Assert.Equal(("https://icons.example/lang-rust.png", "Commit: mostly Rust"), (cards[0].SmallImageUrl, cards[0].SmallText));
        Assert.Equal("Repo: mostly C#", cards[1].SmallText); // most active: the repository's
        Assert.Equal("Repo: mostly C#", cards[2].SmallText); // the pull request's files told nothing
        Assert.Equal("Pull request: mostly Python", composer.Compose(summary, Now, new ChangeLanguages(null, "Python"))[2].SmallText);
    }
}

public class ChangedFilesTests
{
    private static (GitHubClient Client, FakeHttp Http) Make(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var fake = new FakeHttp(answer);
        var http = new HttpClient(fake);
        GitHubClient.Configure(http, "token");
        return (new GitHubClient(http), fake);
    }

    [Fact]
    public async Task A_merge_commits_files_dont_count_they_are_mostly_other_peoples()
    {
        var (client, _) = Make(_ => FakeHttp.Json("""{"sha":"m","parents":[{"sha":"p1"},{"sha":"p2"}],"files":[{"filename":"a.ts","changes":500}]}"""));

        Assert.Empty((await client.GetCommitFilesAsync("me/r", "m", default))!);
    }

    [Fact]
    public async Task A_big_pull_requests_files_are_read_past_the_first_page()
    {
        string Files(int n, string ext, int changes) => "[" + string.Join(",", Enumerable.Range(0, n).Select(i => "{\"filename\":\"f" + i + "." + ext + "\",\"changes\":" + changes + "}")) + "]";
        var (client, http) = Make(r => FakeHttp.Json(r.RequestUri!.Query.EndsWith("&page=1") ? Files(100, "ts", 1) : Files(50, "cs", 3)));

        var files = await client.GetPullRequestFilesAsync("me/r", 7, default);

        Assert.Equal(150, files!.Count);
        Assert.Equal("C#", ChangeLanguage.Of(files));
        Assert.Equal(2, http.Requests.Count);
    }
}
