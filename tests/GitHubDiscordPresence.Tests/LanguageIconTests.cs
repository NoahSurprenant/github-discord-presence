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
        Assert.Equal("Mostly C#", card.SmallText);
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
