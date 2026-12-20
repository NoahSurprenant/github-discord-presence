using GitHubDiscordPresence.Activity;
using GitHubDiscordPresence.Presence;

namespace GitHubDiscordPresence.Tests;

public class CardTypeIconTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-19T20:00:00Z");
    private readonly PresenceComposer _composer = new("me", "https://images.example/private.png", new PresenceIcons("https://icons.example/"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Each_card_shows_what_kind_it_is_public_or_private(bool isPublic)
    {
        var events = new[]
        {
            Events.Merge("3", "me/tools", isPublic, "2026-12-19T19:40:00Z", 12),
            Events.Push("2", "me/tools", isPublic, "2026-12-19T19:00:00Z", 20),
            Events.Push("1", "me/other", true, "2026-12-19T18:00:00Z", 10),
        };
        var commits = new Dictionary<long, IReadOnlyCollection<string>?> { [20] = ["a", "b"], [10] = ["c"] };
        var cards = _composer.Compose(ActivitySummarizer.Summarize(events, commits, Now), Now);

        Assert.Equal(
            ["https://icons.example/card-commit.png", "https://icons.example/card-most-active.png", "https://icons.example/card-merge.png"],
            cards.Select(c => c.SmallImageUrl));
        Assert.Equal(["Latest push", "Most active repo", "Merged pull requests"], cards.Select(c => c.SmallText));
    }
}
