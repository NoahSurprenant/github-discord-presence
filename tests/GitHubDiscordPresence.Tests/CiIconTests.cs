using System.Net;
using GitHubDiscordPresence.Activity;
using GitHubDiscordPresence.GitHub;
using GitHubDiscordPresence.Presence;

namespace GitHubDiscordPresence.Tests;

public class CiIconTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-19T20:00:00Z");
    private readonly PresenceComposer _composer = new("me", "https://images.example/private.png", new PresenceIcons("https://icons.example/"));

    [Theory]
    [InlineData("completed", "success", null, CiState.Passed)]
    [InlineData("completed", "failure", null, CiState.Failed)]
    [InlineData("in_progress", null, null, CiState.Running)]
    [InlineData("queued", null, null, CiState.Running)]
    [InlineData("completed", "success", "failure", CiState.Failed)]
    [InlineData("completed", "success", "pending", CiState.Running)]
    [InlineData("completed", "timed_out", null, CiState.Failed)]
    [InlineData("completed", "action_required", null, CiState.Running)] // waiting for approval, not failed
    public void Checks_and_statuses_combine_into_one_result(string status, string? conclusion, string? commitStatus, CiState expected) =>
        Assert.Equal(expected, CiStatus.Combine([(status, conclusion)], commitStatus is null ? [] : [commitStatus]));

    [Fact]
    public void Cancelled_checks_count_as_neither_and_no_ci_is_no_result()
    {
        Assert.Equal(CiState.Passed, CiStatus.Combine([("completed", "cancelled"), ("completed", "success")], []));
        Assert.Null(CiStatus.Combine([], []));
    }

    [Theory]
    [InlineData(CiState.Passed, "ci-passed", "CI passed on b0b0b0b")]
    [InlineData(CiState.Failed, "ci-failed", "CI failed on b0b0b0b")]
    [InlineData(CiState.Running, "ci-running", "CI running on b0b0b0b")]
    public void The_commits_card_shows_its_commits_ci(CiState state, string icon, string hover)
    {
        var cards = Compose(true, state);

        Assert.Equal($"https://icons.example/{icon}.png", cards[0].SmallImageUrl);
        Assert.Equal(hover, cards[0].SmallText);
        Assert.All(cards.Skip(1), c => Assert.Null(c.SmallImageUrl)); // the other cards aren't about that commit
    }

    [Fact]
    public void No_ci_or_a_private_push_shows_no_icon()
    {
        Assert.Null(Compose(true, null)[0].SmallImageUrl);
        Assert.Null(Compose(false, CiState.Passed)[0].SmallImageUrl);
    }

    [Fact]
    public async Task A_commits_check_runs_and_statuses_are_read()
    {
        var client = new GitHubClient(new HttpClient(new FakeHttp(r => r.RequestUri!.AbsolutePath switch
        {
            "/repos/me/tools/commits/abc/check-runs" => FakeHttp.Json("""{"total_count":2,"check_runs":[{"status":"completed","conclusion":"success"},{"status":"in_progress","conclusion":null}]}"""),
            "/repos/me/tools/commits/abc/status" => FakeHttp.Json("""{"state":"pending","statuses":[]}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        })) { BaseAddress = new Uri(GitHubClient.ApiBase) });

        Assert.Equal(CiState.Running, await client.GetCommitCiAsync("me/tools", "abc", default));
    }

    private IReadOnlyList<PresenceCard> Compose(bool isPublic, CiState? ci)
    {
        var events = new[]
        {
            Events.Push("2", "me/tools", isPublic, "2026-12-19T19:00:00Z", 20),
            Events.Push("1", "me/other", true, "2026-12-19T18:00:00Z", 10),
        };
        var commits = new Dictionary<long, IReadOnlyCollection<string>?> { [20] = ["a", "b"], [10] = ["c"] };
        return _composer.Compose(ActivitySummarizer.Summarize(events, commits, Now), Now, ci);
    }
}
