using GitHubDiscordPresence.Presence;

namespace GitHubDiscordPresence.Tests;

public class SmallIconTests
{
    private static PresenceCard Card() => new("d", "s", "https://images.example/big.png", "big", [], null);

    [Fact]
    public void A_different_small_icon_is_a_different_card()
    {
        var a = Card() with { SmallImageUrl = "https://icons.example/a.png", SmallText = "a" };

        Assert.Equal(a, a with { });
        Assert.NotEqual(a, a with { SmallImageUrl = "https://icons.example/b.png" });
        Assert.NotEqual(a, a with { SmallText = "b" });
    }

    [Fact]
    public void Icons_are_pngs_under_the_base_url()
    {
        Assert.Equal("file:///w/assets/icons/card-commit.png", new PresenceIcons("file:///w/assets/icons/").Url("card-commit"));
        Assert.StartsWith("https://raw.githubusercontent.com/NoahSurprenant/github-discord-presence/master/assets/icons/",
            PresenceIcons.Default.Url("x"));
    }

    [Fact]
    public void Every_icon_the_renderer_makes_is_in_the_repository()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "GitHubDiscordPresence.slnx")))
            root = Path.GetDirectoryName(root)!;
        var icons = Path.Combine(root, "assets", "icons");
        var names = System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Path.Combine(icons, "render.mjs")), @"^  '([a-z-]+)':", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value).ToList();

        Assert.NotEmpty(names);
        Assert.All(names, n => Assert.True(File.Exists(Path.Combine(icons, $"{n}.png")), n));
    }
}
