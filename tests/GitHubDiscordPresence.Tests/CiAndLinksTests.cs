using System.Net;
using GitHubDiscordPresence.Activity;
using GitHubDiscordPresence.GitHub;
using GitHubDiscordPresence.Presence;

namespace GitHubDiscordPresence.Tests;

public class CiAndLinksTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-19T20:00:00Z");
    private readonly PresenceComposer _composer = new("me", "https://images.example/private.png");

    [Theory]
    [InlineData("completed", "success", null, CiState.Passing)]
    [InlineData("completed", "failure", null, CiState.Failing)]
    [InlineData("in_progress", null, null, CiState.Running)]
    [InlineData("queued", null, null, CiState.Running)]
    [InlineData("completed", "success", "failure", CiState.Failing)]
    [InlineData("completed", "success", "pending", CiState.Running)]
    [InlineData("completed", "timed_out", null, CiState.Failing)]
    public void Checks_and_statuses_combine_into_one_result(string status, string? conclusion, string? commitStatus, CiState expected) =>
        Assert.Equal(expected, CiStatus.Combine([(status, conclusion)], commitStatus is null ? [] : [commitStatus]));

    [Fact]
    public void A_cancelled_superseded_run_beside_a_passing_one_still_passes() =>
        Assert.Equal(CiState.Passing, CiStatus.Combine([("completed", "cancelled"), ("completed", "success")], []));

    [Fact]
    public void No_ci_at_all_is_no_result() =>
        Assert.Null(CiStatus.Combine([], []));

    private static (GitHubClient Client, FakeHttp Http) Make(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var fake = new FakeHttp(answer);
        var http = new HttpClient(fake);
        GitHubClient.Configure(http, "token");
        return (new GitHubClient(http), fake);
    }

    [Fact]
    public async Task The_latest_pull_requests_ci_is_read_from_its_head_commit()
    {
        var (client, fake) = Make(r => r.RequestUri!.AbsolutePath switch
        {
            "/search/issues" => FakeHttp.Json("{\"items\":" + Events.Array(Events.SearchItemJson("PlayGrifball/GrifballWebApp", 815, null)) + "}"),
            "/repos/PlayGrifball/GrifballWebApp/pulls/815" => FakeHttp.Json("""{"head":{"sha":"abc"}}"""),
            "/repos/PlayGrifball/GrifballWebApp/commits/abc/check-runs" => FakeHttp.Json("""{"check_runs":[{"status":"completed","conclusion":"success"},{"status":"in_progress","conclusion":null}]}"""),
            "/repos/PlayGrifball/GrifballWebApp/commits/abc/status" => FakeHttp.Json("""{"state":"pending","statuses":[]}"""),
            "/repos/PlayGrifball/GrifballWebApp" => FakeHttp.Json("""{"private":false,"owner":{"avatar_url":"a"}}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });

        var ci = await client.GetLatestPullRequestCiAsync("me", default);

        Assert.Equal(new CiStatus(CiState.Running, "PlayGrifball/GrifballWebApp", true, "a", 815), ci);
        var q = Uri.UnescapeDataString(fake.Requests[0].RequestUri!.Query);
        Assert.Contains("is:pr author:me", q);
        Assert.Contains("sort=updated", q);
    }

    [Fact]
    public async Task No_pull_requests_means_no_icon()
    {
        var (client, _) = Make(_ => FakeHttp.Json("""{"items":[]}"""));

        Assert.Null(await client.GetLatestPullRequestCiAsync("me", default));
    }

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

    [Theory]
    [InlineData(CiState.Passing, "2705", "CI passing · GrifballWebApp #815")]
    [InlineData(CiState.Failing, "274c", "CI failing · GrifballWebApp #815")]
    [InlineData(CiState.Running, "1f7e1", "CI running · GrifballWebApp #815")]
    public void Every_card_carries_the_ci_icon(CiState state, string emoji, string hover)
    {
        var ci = new CiStatus(state, "PlayGrifball/GrifballWebApp", true, "a", 815);

        var cards = _composer.Compose(ActivitySummarizer.Summarize(Events3(true), Commits(), Now), Now, ci);

        Assert.All(cards, c => Assert.Contains(emoji, c.SmallImageUrl));
        Assert.All(cards, c => Assert.Equal(hover, c.SmallText));
    }

    [Fact]
    public void A_private_pull_requests_ci_names_nothing()
    {
        var ci = new CiStatus(CiState.Failing, "me/secret-project", false, null, 3);

        var cards = _composer.Compose(ActivitySummarizer.Summarize(Events3(true), Commits(), Now), Now, ci);

        Assert.All(cards, c => Assert.Equal("CI failing · a private repo", c.SmallText));
    }

    [Fact]
    public void Without_ci_there_is_no_small_icon()
    {
        var cards = _composer.Compose(ActivitySummarizer.Summarize(Events3(true), Commits(), Now), Now);

        Assert.All(cards, c => Assert.Null(c.SmallImageUrl));
    }

    [Fact]
    public void Cards_differing_only_in_links_or_icon_are_not_equal()
    {
        var a = new PresenceCard("d", "s", "i", "t", [], null) { StateUrl = "x" };
        Assert.NotEqual(a, a with { StateUrl = "y" });
        Assert.NotEqual(a, a with { SmallImageUrl = "z" });
    }
}
