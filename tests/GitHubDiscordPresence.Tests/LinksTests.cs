using GitHubDiscordPresence.Activity;
using GitHubDiscordPresence.GitHub;
using GitHubDiscordPresence.Presence;

namespace GitHubDiscordPresence.Tests;

public class LinksTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-19T20:00:00Z");
    private readonly PresenceComposer _composer = new("me", "https://images.example/private.png");

    private static List<GitHubEvent> Events3(bool isPublic) =>
    [
        Events.Merge("3", "me/tools", isPublic, "2026-12-19T19:40:00Z", 12),
        Events.Push("2", "me/tools", isPublic, "2026-12-19T19:00:00Z", 20),
        Events.Push("1", "me/other", true, "2026-12-19T18:00:00Z", 10),
    ];

    private static Dictionary<long, IReadOnlyCollection<string>?> Commits() => new() { [20] = ["a", "b"], [10] = ["c"] };

    [Fact]
    public void Public_lines_link_to_the_repository_and_the_pull_request()
    {
        var cards = _composer.Compose(ActivitySummarizer.Summarize(Events3(true), Commits(), Now), Now);

        Assert.All(cards, c => Assert.Equal("https://github.com/me", c.DetailsUrl));
        Assert.Equal("https://github.com/me/tools", cards[0].StateUrl); // pushed to
        Assert.Equal("https://github.com/me/tools", cards[1].StateUrl); // most active
        Assert.Equal("https://github.com/me/tools/pull/12", cards[2].StateUrl); // the merged pull request
    }

    [Fact]
    public void Private_lines_link_nowhere()
    {
        var cards = _composer.Compose(ActivitySummarizer.Summarize(Events3(false), Commits(), Now), Now);

        Assert.Null(cards[0].StateUrl);
        Assert.Null(cards[2].StateUrl);
        Assert.All(cards, c => Assert.DoesNotContain("tools", c.StateUrl ?? ""));
    }

    [Fact]
    public void The_merge_cards_button_opens_the_pull_request()
    {
        var cards = _composer.Compose(ActivitySummarizer.Summarize(Events3(true), Commits(), Now), Now);

        Assert.Equal(new PresenceButton("Open #12", "https://github.com/me/tools/pull/12"), cards[2].Buttons[0]);
        Assert.Equal(new PresenceButton("Open tools", "https://github.com/me/tools"), cards[0].Buttons[0]); // the others open the repo
    }

    [Fact]
    public void No_card_carries_a_small_icon()
    {
        // A coloured dot by the name reads as Discord's online/busy/away status: the presence sets none.
        var cards = _composer.Compose(ActivitySummarizer.Summarize(Events3(true), Commits(), Now), Now);

        Assert.All(cards, c => Assert.Null(c.SmallImageUrl));
    }

    [Fact]
    public void Cards_differing_only_in_links_are_not_equal()
    {
        var a = new PresenceCard("d", "s", "i", "t", [], null) { StateUrl = "x" };
        Assert.NotEqual(a, a with { StateUrl = "y" });
        Assert.NotEqual(a, a with { DetailsUrl = "z" });
    }
}
