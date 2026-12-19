using System.Net;
using GitHubDiscordPresence.GitHub;
using Microsoft.Extensions.Logging.Abstractions;

namespace GitHubDiscordPresence.Tests;

public class GitHubTests
{
    private static readonly DateTimeOffset Since = DateTimeOffset.Parse("2026-12-18T20:00:00Z");

    private static (GitHubClient Client, FakeHttp Http) Make(Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var fake = new FakeHttp(answer);
        var http = new HttpClient(fake);
        GitHubClient.Configure(http, "token");
        return (new GitHubClient(http), fake);
    }

    [Fact]
    public async Task An_unchanged_timeline_is_asked_for_by_ETag_and_kept()
    {
        var calls = 0;
        var (client, fake) = Make(_ =>
        {
            if (calls++ > 0)
                return new HttpResponseMessage(HttpStatusCode.NotModified) { Headers = { { "X-Poll-Interval", "90" } } };
            var r = FakeHttp.Json(Events.Array(Events.Push("1", "me/tools", true, "2026-12-19T19:00:00Z", 10)));
            r.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue("\"v1\"");
            r.Headers.Add("X-Poll-Interval", "60");
            return r;
        });

        var first = await client.GetEventsAsync("me", Since, default);
        var second = await client.GetEventsAsync("me", Since, default);

        Assert.True(first.Changed);
        Assert.False(second.Changed);
        Assert.Single(second.Events);
        Assert.Equal(TimeSpan.FromSeconds(90), second.PollInterval);
        Assert.Equal("\"v1\"", fake.Requests[1].Headers.IfNoneMatch.Single().ToString());
        Assert.Equal("Bearer", fake.Requests[0].Headers.Authorization!.Scheme);
    }

    [Fact]
    public async Task Pages_stop_once_they_reach_past_the_window()
    {
        var full = Enumerable.Range(0, 100).Select(i => Events.Other($"{i}", "me/tools", "2026-12-19T10:00:00Z")).ToList();
        full[^1] = Events.Other("99", "me/tools", "2026-12-18T10:00:00Z");
        var (client, fake) = Make(_ => FakeHttp.Json(Events.Array([.. full])));

        var page = await client.GetEventsAsync("me", Since, default);

        Assert.Single(fake.Requests);
        Assert.Equal(100, page.Events.Count);
    }

    [Fact]
    public async Task Only_the_users_own_commits_in_a_push_count()
    {
        var (client, fake) = Make(r => FakeHttp.Json("""
            {"commits":[
              {"sha":"a","author":{"login":"Me"}},
              {"sha":"b","author":{"login":"someone-else"}},
              {"sha":"c","author":null},
              {"sha":"d","author":{"login":"me"}}]}
            """));
        var counter = new CommitCounter(client, NullLogger<CommitCounter>.Instance);
        var push = Parse(Events.Push("1", "me/tools", true, "2026-12-19T19:00:00Z", 10, before: "old", head: "new"));

        var result = await counter.CountAsync([push], "me", default);
        await counter.CountAsync([push], "me", default);

        Assert.Equal(new[] { "a", "d" }, result[10].Order());
        Assert.Single(fake.Requests); // a push never changes: asked once
        Assert.Equal("/repos/me/tools/compare/old...new", fake.Requests[0].RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task A_new_branch_is_compared_with_the_default_branch()
    {
        var (client, fake) = Make(r => r.RequestUri!.AbsolutePath == "/repos/me/tools"
            ? FakeHttp.Json("""{"default_branch":"master"}""")
            : FakeHttp.Json("""{"commits":[{"sha":"a","author":{"login":"me"}}]}"""));
        var counter = new CommitCounter(client, NullLogger<CommitCounter>.Instance);
        var push = Parse(Events.Push("1", "me/tools", true, "2026-12-19T19:00:00Z", 10, before: new string('0', 40), head: "new"));

        var result = await counter.CountAsync([push], "me", default);

        Assert.Equal(new[] { "a" }, result[10]);
        Assert.Equal("/repos/me/tools/compare/master...new", fake.Requests[1].RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task A_push_that_can_no_longer_be_compared_counts_nothing()
    {
        var (client, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var counter = new CommitCounter(client, NullLogger<CommitCounter>.Instance);
        var push = Parse(Events.Push("1", "me/tools", true, "2026-12-19T19:00:00Z", 10));

        var result = await counter.CountAsync([push], "me", default);

        Assert.Empty(result[10]);
    }

    [Fact]
    public async Task A_server_error_is_not_remembered_as_no_commits()
    {
        var fail = true;
        var (client, _) = Make(_ => fail
            ? new HttpResponseMessage(HttpStatusCode.BadGateway)
            : FakeHttp.Json("""{"commits":[{"sha":"a","author":{"login":"me"}}]}"""));
        var counter = new CommitCounter(client, NullLogger<CommitCounter>.Instance);
        var push = Parse(Events.Push("1", "me/tools", true, "2026-12-19T19:00:00Z", 10));

        await Assert.ThrowsAsync<HttpRequestException>(() => counter.CountAsync([push], "me", default));
        fail = false;
        var result = await counter.CountAsync([push], "me", default);

        Assert.Single(result[10]);
    }

    private static GitHubEvent Parse(string json) => GitHubEvent.Parse(System.Text.Json.JsonDocument.Parse(json).RootElement);
}
