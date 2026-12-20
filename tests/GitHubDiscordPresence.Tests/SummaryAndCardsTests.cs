using GitHubDiscordPresence.Activity;
using GitHubDiscordPresence.GitHub;
using GitHubDiscordPresence.Presence;

namespace GitHubDiscordPresence.Tests;

public class SummaryAndCardsTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-19T20:00:00Z");
    private readonly PresenceComposer _composer = new("me", "https://images.example/private.png");

    private static List<GitHubEvent> Parse(params GitHubEvent[] events) => [.. events];

    private static Dictionary<long, IReadOnlyCollection<string>?> Commits(params (long Push, string[]? Shas)[] pushes) =>
        pushes.ToDictionary(p => p.Push, p => (IReadOnlyCollection<string>?)p.Shas);

    [Fact]
    public void Counts_commits_repos_and_the_latest_push_in_the_last_24_hours()
    {
        var events = Parse(
            Events.Push("3", "PlayGrifball/Grif", true, "2026-12-19T19:55:00Z", 30, org: "PlayGrifball"),
            Events.Push("2", "me/tools", true, "2026-12-19T12:00:00Z", 20),
            Events.Push("1", "me/old", true, "2026-12-18T19:00:00Z", 10)); // outside the window
        var summary = ActivitySummarizer.Summarize(events, Commits((30, ["a", "b"]), (20, ["c"]), (10, ["d", "e"])), Now);

        Assert.Equal(3, summary.Commits);
        Assert.Equal(2, summary.Repos);
        Assert.Equal("Grif", summary.LatestPush!.Repo.ShortName);

        var main = _composer.Compose(summary, Now)[0];
        Assert.Equal("3 commits · 2 repos · last 24h", main.Details);
        Assert.Equal("Pushed to Grif", main.State);
        Assert.Equal("https://avatars.example/PlayGrifball", main.LargeImageUrl);
        Assert.Equal("PlayGrifball/Grif", main.LargeText);
        Assert.Equal(new[] { "Open commit b0b0b0b", "GitHub profile" }, main.Buttons.Select(b => b.Label));
        Assert.Equal("https://github.com/PlayGrifball/Grif/commit/" + Events.Head, main.Buttons[0].Url);
    }

    [Fact]
    public void A_commit_pushed_twice_counts_once()
    {
        var events = Parse(
            Events.Push("2", "me/tools", true, "2026-12-19T19:00:00Z", 20),
            Events.Push("1", "me/tools", true, "2026-12-19T18:00:00Z", 10));
        var summary = ActivitySummarizer.Summarize(events, Commits((20, ["a", "b"]), (10, ["a"])), Now);

        Assert.Equal(2, summary.Commits);
        Assert.Equal(2, summary.MostActive!.Commits);
    }

    [Fact]
    public void A_private_repository_is_never_named_linked_or_pictured()
    {
        var events = Parse(
            Events.Push("3", "me/secret-project", false, "2026-12-19T19:59:30Z", 30, org: "SecretOrg"),
            Events.Merge("2", "me/secret-project", false, "2026-12-19T19:00:00Z", 42),
            Events.Push("1", "me/tools", true, "2026-12-19T10:00:00Z", 10));
        var summary = ActivitySummarizer.Summarize(events, Commits((30, ["a", "b", "c"]), (10, ["d"])), Now);
        var cards = _composer.Compose(summary, Now);

        Assert.Equal(3, cards.Count);
        Assert.Equal("Pushed to a private repo", cards[0].State);
        Assert.Equal("Most active repo: a private repo", cards[1].State);
        Assert.Equal("Merged: a private repo", cards[2].State);
        var everything = string.Join("|", cards.Select(c =>
            c.Details + "|" + c.State + "|" + c.LargeImageUrl + "|" + c.LargeText + "|" + string.Join("|", c.Buttons.Select(b => b.Label + " " + b.Url))));
        Assert.DoesNotContain("secret", everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("#42", everything);
        Assert.All(cards, c => Assert.Equal("https://images.example/private.png", c.LargeImageUrl));
        Assert.All(cards, c => Assert.Equal(new[] { "GitHub profile" }, c.Buttons.Select(b => b.Label)));
    }

    [Fact]
    public void Merged_pull_requests_get_their_own_card()
    {
        var events = Parse(
            Events.Merge("2", "PlayGrifball/Grif", true, "2026-12-19T17:00:00Z", 812),
            Events.Merge("1", "PlayGrifball/Grif", true, "2026-12-19T09:00:00Z", 800),
            Events.Push("0", "PlayGrifball/Grif", true, "2026-12-19T16:00:00Z", 5));
        var cards = _composer.Compose(ActivitySummarizer.Summarize(events, Commits((5, ["a"])), Now), Now);

        // One repository: no "most active" card.
        Assert.Equal(2, cards.Count);
        Assert.Equal("1 commit · 1 repo · last 24h", cards[0].Details);
        Assert.Equal("2 pull requests merged · last 24h", cards[1].Details);
        Assert.Equal("Merged: Grif #812", cards[1].State);
    }

    [Fact]
    public void A_push_with_none_of_your_commits_is_a_bots_and_not_shown()
    {
        // ArgoCD Image Updater pushes its digest bumps under the owner's account.
        var events = Parse(
            Events.Push("2", "me/homelab", false, "2026-12-19T19:55:00Z", 20),
            Events.Push("1", "me/tools", true, "2026-12-19T18:00:00Z", 10));
        var summary = ActivitySummarizer.Summarize(events, Commits((20, []), (10, ["a"])), Now);

        Assert.Equal(1, summary.Pushes);
        Assert.Equal("tools", summary.LatestPush!.Repo.ShortName);
    }

    [Fact]
    public void A_push_whose_commits_GitHub_cant_say_still_counts_as_a_push()
    {
        var events = Parse(Events.Push("1", "me/tools", true, "2026-12-19T19:00:00Z", 10));
        var cards = _composer.Compose(ActivitySummarizer.Summarize(events, Commits((10, null)), Now), Now);

        Assert.Equal("1 push · last 24h", cards[0].Details);
    }

    [Fact]
    public void Repositories_count_only_where_your_commits_landed()
    {
        var events = Parse(
            Events.Push("2", "me/tools", true, "2026-12-19T19:00:00Z", 20),
            Events.Push("1", "other/merged-into", true, "2026-12-19T18:00:00Z", 10));
        var cards = _composer.Compose(ActivitySummarizer.Summarize(events, Commits((20, ["a"]), (10, [])), Now), Now);

        Assert.Equal("1 commit · 1 repo · last 24h", cards[0].Details);
        Assert.DoesNotContain(cards, c => c.State.StartsWith("Most active"));
    }

    [Fact]
    public void The_most_active_card_counts_on_top_and_names_the_repository_below_like_the_others()
    {
        var events = Parse(
            Events.Push("2", "me/pspsps", true, "2026-12-19T19:00:00Z", 20),
            Events.Push("1", "me/tools", true, "2026-12-19T18:00:00Z", 10));
        var cards = _composer.Compose(ActivitySummarizer.Summarize(events, Commits((20, ["a", "b"]), (10, ["c"])), Now), Now);

        Assert.Equal("2 of 3 commits · last 24h", cards[1].Details);
        Assert.Equal("Most active repo: pspsps", cards[1].State);
        Assert.Equal("https://github.com/me/pspsps", cards[1].StateUrl);
    }

    [Fact]
    public void Every_card_counts_from_the_latest_push_or_merge()
    {
        // Discord's timer counts from Since; the same on every card, so it doesn't restart when the cards rotate.
        var events = Parse(
            Events.Merge("3", "PlayGrifball/Grif", true, "2026-12-19T19:40:00Z", 812),
            Events.Push("2", "me/pspsps", true, "2026-12-19T19:00:00Z", 20),
            Events.Push("1", "me/tools", true, "2026-12-19T18:00:00Z", 10));
        var cards = _composer.Compose(ActivitySummarizer.Summarize(events, Commits((20, ["a", "b"]), (10, ["c"])), Now), Now);

        Assert.Equal(3, cards.Count);
        Assert.All(cards, c => Assert.Equal(DateTimeOffset.Parse("2026-12-19T19:40:00Z"), c.Since));
        Assert.All(cards, c => Assert.DoesNotContain(" ago", c.State));
    }

    [Fact]
    public void Cards_with_different_start_times_are_not_equal()
    {
        PresenceCard Make(string at) => new("d", "s", "i", "t", [], DateTimeOffset.Parse(at));
        Assert.NotEqual(Make("2026-12-19T19:00:00Z"), Make("2026-12-19T19:05:00Z"));
    }

    [Fact]
    public void A_quiet_day_shows_nothing()
    {
        var events = Parse(
            Events.Push("1", "me/tools", true, "2026-12-17T19:00:00Z", 10));
        var summary = ActivitySummarizer.Summarize(events, Commits((10, ["a"])), Now);

        Assert.True(summary.IsEmpty);
        Assert.Empty(_composer.Compose(summary, Now));
    }

    [Fact]
    public void Long_names_are_cut_to_Discords_limits()
    {
        var name = new string('x', 200);
        var events = Parse(
            Events.Push("2", $"me/{name}", true, "2026-12-19T19:00:00Z", 20),
            Events.Push("1", "me/small", true, "2026-12-19T18:00:00Z", 10));
        var cards = _composer.Compose(ActivitySummarizer.Summarize(events, Commits((20, ["a", "b"]), (10, ["c"])), Now), Now);

        Assert.Equal(PresenceComposer.MaxTextLength, cards[0].State.Length);
        Assert.EndsWith("…", cards[0].State);
        // The most active card's button names the repository
        Assert.Equal(PresenceComposer.MaxButtonLabelLength, cards[1].Buttons[0].Label.Length);
    }

    [Fact]
    public void The_commits_card_links_the_latest_commit_by_its_short_sha()
    {
        const string sha = "0123456789abcdef0123456789abcdef01234567";
        var events = Parse(Events.Push("1", "me/pspsps", true, "2026-12-19T19:00:00Z", 10, head: sha));
        var card = _composer.Compose(ActivitySummarizer.Summarize(events, Commits((10, ["a"])), Now), Now)[0];

        Assert.Equal("Pushed to pspsps", card.State);
        Assert.Equal($"https://github.com/me/pspsps/commit/{sha}", card.StateUrl);
        Assert.Equal(new PresenceButton("Open commit 0123456", $"https://github.com/me/pspsps/commit/{sha}"), card.Buttons[0]);
    }

    [Fact]
    public void A_push_without_a_head_commit_links_the_repository()
    {
        var events = Parse(Events.Push("1", "me/pspsps", true, "2026-12-19T19:00:00Z", 10, head: ""));
        var card = _composer.Compose(ActivitySummarizer.Summarize(events, Commits((10, ["a"])), Now), Now)[0];

        Assert.Equal("https://github.com/me/pspsps", card.StateUrl);
        Assert.Equal(new PresenceButton("Open pspsps", "https://github.com/me/pspsps"), card.Buttons[0]);
    }


    [Fact]
    public void Equal_cards_are_equal_by_value()
    {
        PresenceCard Make() => new("d", "s", "i", "t", [new PresenceButton("l", "u")], DateTimeOffset.UnixEpoch);
        Assert.Equal(Make(), Make());
        Assert.True(Make() == Make());
    }
}
