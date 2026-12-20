using GitHubDiscordPresence.Presence;

namespace GitHubDiscordPresence.Tests;

public class PreviewPageTests
{
    [Fact]
    public void Every_card_is_shown_in_public_and_private()
    {
        var cards = PreviewPage.Cards();

        Assert.Equal(8, cards.Count);
        Assert.Equal(["Commits card", "Most active repo", "Merges card"], cards.Take(3).Select(c => c.Title.Split(" · ")[0]));
        Assert.All(cards.Take(3), c => Assert.EndsWith("public repo", c.Title));
        Assert.All(cards.Skip(3).Take(3), c => Assert.EndsWith("private repo", c.Title));
        Assert.Equal(["Commits card · CI failed", "Commits card · CI running"], cards.Skip(6).Select(c => c.Title));
    }

    [Fact]
    public void The_page_shows_what_the_cards_say()
    {
        var page = PreviewPage.Render();

        foreach (var (_, card) in PreviewPage.Cards())
        {
            Assert.Contains(System.Net.WebUtility.HtmlEncode(card.Details), page);
            Assert.Contains(System.Net.WebUtility.HtmlEncode(card.State), page);
            Assert.All(card.Buttons, b => Assert.Contains(b.Url, page));
        }
        Assert.Contains("Open #815", page);
        Assert.Contains("https://github.com/github/docs/pull/815", page);
    }

    [Fact]
    public void Each_line_note_quotes_the_line_and_says_where_it_goes()
    {
        var page = PreviewPage.Render();
        string E(string s) => System.Net.WebUtility.HtmlEncode(s);

        Assert.Contains(E("Line 1 \"6 of 8 commits · last 24h\" → https://github.com/octocat"), page);
        Assert.Contains(E("Line 2 \"Most active repo: hello-world\" → https://github.com/octocat/hello-world"), page);
        Assert.Contains(E("Line 2 \"Merged: a private repo\" → not a link (private)"), page);
    }

    [Fact]
    public void Private_cards_name_no_private_repository()
    {
        var page = PreviewPage.Render();
        var privateCards = PreviewPage.Cards().Skip(3).Take(3).Select(c => c.Card);

        Assert.All(privateCards, c => Assert.DoesNotContain("hello-world", c.Details + c.State + c.StateUrl));
        Assert.Contains("a private repo", page);
    }
}
