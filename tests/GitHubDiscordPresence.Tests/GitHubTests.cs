using System.Net;
using GitHubDiscordPresence.GitHub;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace GitHubDiscordPresence.Tests;

public class GitHubTests
{
    private static readonly DateTimeOffset Since = DateTimeOffset.Parse("2026-12-18T20:00:00Z");

    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-19T20:00:00Z"));

    private (GitHubClient Client, FakeHttp Http) Make(Func<HttpRequestMessage, HttpResponseMessage> answer, ILogger<GitHubClient>? logger = null)
    {
        var fake = new FakeHttp(answer);
        var http = new HttpClient(fake);
        GitHubClient.Configure(http, "token");
        return (new GitHubClient(http, logger, _time), fake);
    }

    private static string Path(HttpRequestMessage r) => r.RequestUri!.AbsolutePath;

    [Fact]
    public async Task Repositories_are_listed_by_last_push_until_they_fall_out_of_the_window()
    {
        var page1 = Enumerable.Range(0, 100).Select(i => Events.RepoJson($"me/r{i}", false, "2026-12-19T10:00:00Z")).ToArray();
        var page2 = new[]
        {
            Events.RepoJson("PlayGrifball/GrifballWebApp", false, "2026-12-19T09:00:00Z"),
            Events.RepoJson("me/old", true, "2026-12-01T09:00:00Z"),
            Events.RepoJson("me/empty", true, null),
        };
        var (client, fake) = Make(r => FakeHttp.Json(Events.Array(r.RequestUri!.Query.EndsWith("&page=1") ? page1 : page2)));

        var repos = await client.GetRecentReposAsync(Since, default);

        Assert.Equal(101, repos.Count); // the old and the never-pushed repositories are left out
        Assert.Contains(repos, r => r.FullName == "PlayGrifball/GrifballWebApp" && !r.IsPrivate);
        Assert.Equal(2, fake.Requests.Count);
        var query = Uri.UnescapeDataString(fake.Requests[0].RequestUri!.Query);
        Assert.Contains("sort=pushed", query);
        Assert.Contains("affiliation=owner,collaborator,organization_member", query); // forks, collaborations, organizations
    }

    [Fact]
    public async Task Merged_pull_requests_come_from_search_in_any_repository()
    {
        var (client, fake) = Make(r => Path(r) switch
        {
            "/search/issues" => FakeHttp.Json("{\"items\":" + Events.Array(
                Events.SearchItemJson("someone/upstream", 12, "2026-12-19T18:00:00Z"),
                Events.SearchItemJson("me/secret", 3, "2026-12-19T17:00:00Z"),
                Events.SearchItemJson("me/closed", 4, null)) + "}"),
            "/repos/someone/upstream" => FakeHttp.Json("""{"private":false,"owner":{"avatar_url":"https://avatars.example/someone"}}"""),
            "/repos/me/secret" => FakeHttp.Json("""{"private":true,"owner":{"avatar_url":"https://avatars.example/me"}}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });

        var merged = await client.SearchMergedPullRequestsAsync("me", Since, default);

        Assert.Equal(2, merged.Count); // the closed, unmerged one is not a merge
        Assert.Equal(("someone/upstream", true, 12), (merged[0].RepoName, merged[0].IsPublic, merged[0].PullRequest!.Number));
        Assert.Equal("https://avatars.example/someone", merged[0].AvatarUrl);
        Assert.False(merged[1].IsPublic);
        var q = Uri.UnescapeDataString(fake.Requests[0].RequestUri!.Query);
        Assert.Contains("is:pr author:me is:merged merged:>=2026-12-18T20:00:00Z", q);
    }

    [Fact]
    public async Task A_merge_in_a_repository_that_cant_be_read_is_treated_as_private()
    {
        var (client, _) = Make(r => Path(r) == "/search/issues"
            ? FakeHttp.Json($$"""{"items":[{{Events.SearchItemJson("gone/repo", 1, "2026-12-19T18:00:00Z")}}]}""")
            : new HttpResponseMessage(HttpStatusCode.NotFound));

        var merged = await client.SearchMergedPullRequestsAsync("me", Since, default);

        Assert.False(merged.Single().IsPublic);
    }

    [Fact]
    public async Task A_repositorys_activity_is_read_again_only_when_its_last_push_changes()
    {
        var pushedAt = "2026-12-19T19:00:00Z";
        var (client, fake) = Make(r => Path(r) switch
        {
            "/user/repos" => FakeHttp.Json(Events.Array(Events.RepoJson("me/tools", false, pushedAt))),
            "/repos/me/tools/activity" => FakeHttp.Json(Events.Array(
                Events.ActivityJson(1, "push", "2026-12-19T19:00:00Z"), Events.ActivityJson(2, "pr_merge", "2026-12-19T18:00:00Z"))),
            "/search/issues" => FakeHttp.Json("""{"items":[]}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });
        var source = new ActivitySource(client, NullLogger<ActivitySource>.Instance);
        int ActivityCalls() => fake.Requests.Count(r => Path(r).EndsWith("/activity"));

        var first = await source.GetAsync("me", Since, TokenKind.Classic, default);
        await source.GetAsync("me", Since, TokenKind.Classic, default);
        Assert.Equal(1, ActivityCalls());
        pushedAt = "2026-12-19T19:30:00Z";
        await source.GetAsync("me", Since, TokenKind.Classic, default);

        Assert.Equal(2, ActivityCalls());
        Assert.Single(first); // the push; the merge comes from search
        Assert.Contains("actor=me", fake.Requests.First(r => Path(r).EndsWith("/activity")).RequestUri!.Query);
    }

    [Fact]
    public async Task A_failed_repository_lookup_is_not_remembered_as_private()
    {
        var limited = true;
        var (client, _) = Make(r => Path(r) == "/search/issues"
            ? FakeHttp.Json("{\"items\":" + Events.Array(Events.SearchItemJson("PlayGrifball/GrifballWebApp", 9, "2026-12-19T18:00:00Z")) + "}")
            // GitHub's secondary rate limit: a 403 without X-RateLimit-Remaining: 0
            : limited ? new HttpResponseMessage(HttpStatusCode.Forbidden)
            : FakeHttp.Json("""{"private":false,"owner":{"avatar_url":"https://avatars.example/PlayGrifball"}}"""));

        Assert.False((await client.SearchMergedPullRequestsAsync("me", Since, default)).Single().IsPublic); // unknown: hidden this time
        limited = false;
        Assert.True((await client.SearchMergedPullRequestsAsync("me", Since, default)).Single().IsPublic);
    }

    [Fact]
    public async Task A_full_page_of_activity_or_merges_is_logged()
    {
        var logger = new ListLogger<GitHubClient>();
        var full = Enumerable.Range(1, 100).Select(i => Events.ActivityJson(i, "push", "2026-12-19T19:00:00Z")).ToArray();
        var (client, _) = Make(r => Path(r) == "/search/issues"
            ? FakeHttp.Json("{\"items\":" + Events.Array(Enumerable.Range(1, 100).Select(i => Events.SearchItemJson("me/tools", i, "2026-12-19T18:00:00Z")).ToArray()) + "}")
            : Path(r) == "/repos/me/tools" ? FakeHttp.Json("""{"private":false,"owner":{"avatar_url":"a"}}""")
            : FakeHttp.Json(Events.Array(full)), logger);

        await client.GetRepoActivityAsync(new RecentRepo("me/tools", false, null, null), "me", default);
        await client.SearchMergedPullRequestsAsync("me", Since, default);

        Assert.Equal(2, logger.Entries.Count(e => e.Level == LogLevel.Warning && e.Message.Contains("older ones aren't counted")));
    }

    [Fact]
    public async Task A_fine_grained_token_that_sees_no_private_repository_is_warned_about()
    {
        var (client, _) = Make(r => Path(r) switch
        {
            "/user/repos" => FakeHttp.Json(Events.Array(Events.RepoJson("me/tools", false, "2026-12-19T19:00:00Z"))),
            "/search/issues" => FakeHttp.Json("""{"items":[]}"""),
            _ => FakeHttp.Json("[]"),
        });
        var logger = new ListLogger<ActivitySource>();

        await new ActivitySource(client, logger).GetAsync("me", Since, TokenKind.FineGrained, default);

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("none of your private repositories"));
    }

    [Fact]
    public async Task A_classic_token_without_private_repositories_is_not_warned_about()
    {
        var (client, _) = Make(r => Path(r) switch
        {
            "/user/repos" => FakeHttp.Json(Events.Array(Events.RepoJson("me/tools", false, "2026-12-19T19:00:00Z"))),
            "/search/issues" => FakeHttp.Json("""{"items":[]}"""),
            _ => FakeHttp.Json("[]"),
        });
        var logger = new ListLogger<ActivitySource>();

        await new ActivitySource(client, logger).GetAsync("me", Since, TokenKind.Classic, default);

        Assert.DoesNotContain(logger.Entries, e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task A_failed_activity_read_is_not_kept_until_the_next_push()
    {
        var fail = true;
        var (client, fake) = Make(r => Path(r) switch
        {
            "/user/repos" => FakeHttp.Json(Events.Array(Events.RepoJson("me/tools", false, "2026-12-19T12:00:00Z"))),
            "/repos/me/tools/activity" => fail
                ? new HttpResponseMessage(HttpStatusCode.Forbidden) // the secondary rate limit
                : FakeHttp.Json(Events.Array(Events.ActivityJson(1, "push", "2026-12-19T12:00:00Z"))),
            _ => FakeHttp.Json("""{"items":[]}"""),
        });
        var source = new ActivitySource(client, NullLogger<ActivitySource>.Instance, _time);

        Assert.Empty(await source.GetAsync("me", Since, TokenKind.Classic, default));
        fail = false;
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Single(await source.GetAsync("me", Since, TokenKind.Classic, default)); // same pushed_at, read again
    }

    [Fact]
    public async Task Activity_read_just_after_a_push_is_read_again_until_it_settles()
    {
        // pushed_at is 19:59; the first read (20:00) is before GitHub's activity has the push.
        var withPush = false;
        var (client, fake) = Make(r => Path(r) switch
        {
            "/user/repos" => FakeHttp.Json(Events.Array(Events.RepoJson("me/tools", false, "2026-12-19T19:59:00Z"))),
            "/repos/me/tools/activity" => FakeHttp.Json(withPush ? Events.Array(Events.ActivityJson(1, "push", "2026-12-19T19:59:00Z")) : "[]"),
            _ => FakeHttp.Json("""{"items":[]}"""),
        });
        var source = new ActivitySource(client, NullLogger<ActivitySource>.Instance, _time);
        int ActivityCalls() => fake.Requests.Count(r => Path(r).EndsWith("/activity"));

        Assert.Empty(await source.GetAsync("me", Since, TokenKind.Classic, default));
        withPush = true;
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Single(await source.GetAsync("me", Since, TokenKind.Classic, default));

        // Once the push is well in the past, an unchanged pushed_at isn't read again.
        _time.Advance(TimeSpan.FromMinutes(30));
        var before = ActivityCalls();
        await source.GetAsync("me", Since, TokenKind.Classic, default);
        await source.GetAsync("me", Since, TokenKind.Classic, default);
        Assert.Equal(before + 1, ActivityCalls()); // one settling read after the window, then cached
    }

    [Fact]
    public async Task A_repository_made_private_stops_showing_within_the_hour()
    {
        var isPrivate = false;
        var (client, _) = Make(r => Path(r) == "/search/issues"
            ? FakeHttp.Json("{\"items\":" + Events.Array(Events.SearchItemJson("someone/upstream", 3, "2026-12-19T18:00:00Z")) + "}")
            : FakeHttp.Json("{\"private\":" + (isPrivate ? "true" : "false") + ",\"owner\":{\"avatar_url\":\"a\"}}"));

        Assert.True((await client.SearchMergedPullRequestsAsync("me", Since, default)).Single().IsPublic);
        isPrivate = true;
        _time.Advance(TimeSpan.FromMinutes(61));

        Assert.False((await client.SearchMergedPullRequestsAsync("me", Since, default)).Single().IsPublic);
    }

    [Fact]
    public async Task An_unreadable_repository_is_not_asked_about_every_poll()
    {
        var (client, fake) = Make(r => Path(r) == "/search/issues"
            ? FakeHttp.Json("{\"items\":" + Events.Array(Events.SearchItemJson("gone/repo", 1, "2026-12-19T18:00:00Z")) + "}")
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        int Lookups() => fake.Requests.Count(r => Path(r) == "/repos/gone/repo");

        await client.SearchMergedPullRequestsAsync("me", Since, default);
        _time.Advance(TimeSpan.FromMinutes(1));
        await client.SearchMergedPullRequestsAsync("me", Since, default);
        Assert.Equal(1, Lookups());

        _time.Advance(TimeSpan.FromMinutes(15));
        await client.SearchMergedPullRequestsAsync("me", Since, default);
        Assert.Equal(2, Lookups()); // asked again after a while
    }

    [Fact]
    public async Task Unknown_commits_are_asked_about_again_after_a_while()
    {
        var fail = true;
        var (client, _) = Make(_ => fail
            ? new HttpResponseMessage(HttpStatusCode.Forbidden) // the secondary rate limit
            : FakeHttp.Json("""{"commits":[{"sha":"a","author":{"login":"me"}}]}"""));
        var counter = new CommitCounter(client, NullLogger<CommitCounter>.Instance, _time);
        var push = Events.Push("1", "me/tools", true, "2026-12-19T19:00:00Z", 10);

        Assert.Null((await counter.CountAsync([push], "me", default))[10]);
        fail = false;
        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Null((await counter.CountAsync([push], "me", default))[10]); // not asked again right away
        _time.Advance(TimeSpan.FromMinutes(15));

        Assert.Single((await counter.CountAsync([push], "me", default))[10]!);
    }

    [Fact]
    public async Task A_fine_grained_token_without_Contents_is_told_private_pushes_wont_show()
    {
        var (client, _) = Make(r => Path(r) switch
        {
            "/user/repos" => FakeHttp.Json(Events.Array(Events.RepoJson("me/secret", true, "2026-12-19T19:00:00Z"))),
            "/repos/me/secret/commits" => new HttpResponseMessage(HttpStatusCode.Forbidden),
            "/search/issues" => FakeHttp.Json("""{"items":[]}"""),
            _ => new HttpResponseMessage(HttpStatusCode.Forbidden),
        });
        var logger = new ListLogger<ActivitySource>();

        await new ActivitySource(client, logger, _time).GetAsync("me", Since, TokenKind.FineGrained, default);

        // GitHub puts a repository's activity under Contents: read, so without it private pushes don't show at all.
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Contents: read")
            && e.Message.Contains("private pushes don't show"));
    }

    [Fact]
    public async Task A_fine_grained_token_with_private_repositories_but_a_quiet_day_is_not_warned_about()
    {
        var (client, _) = Make(r => Path(r) switch
        {
            "/user/repos" when r.RequestUri!.Query.Contains("visibility=private") => FakeHttp.Json(Events.Array(Events.RepoJson("me/secret", true, "2026-12-01T00:00:00Z"))),
            "/user/repos" => FakeHttp.Json(Events.Array(Events.RepoJson("me/tools", false, "2026-12-19T19:00:00Z"))),
            "/search/issues" => FakeHttp.Json("""{"items":[]}"""),
            _ => FakeHttp.Json("[]"),
        });
        var logger = new ListLogger<ActivitySource>();

        await new ActivitySource(client, logger, _time).GetAsync("me", Since, TokenKind.FineGrained, default);

        Assert.DoesNotContain(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("none of your private repositories"));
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
        var push = Events.Push("1", "me/tools", true, "2026-12-19T19:00:00Z", 10, before: "old", head: "new");

        var result = await counter.CountAsync([push], "me", default);
        await counter.CountAsync([push], "me", default);

        Assert.Equal(new[] { "a", "d" }, result[10]!.Order());
        Assert.Single(fake.Requests); // a push never changes: asked once
        Assert.Equal("/repos/me/tools/compare/old...new", fake.Requests[0].RequestUri!.AbsolutePath);
        // per_page pages the compare's commits (at most 100 a page); without it the response lists up to 250.
        Assert.DoesNotContain("per_page", fake.Requests[0].RequestUri!.Query);
    }

    [Fact]
    public async Task A_new_branch_is_compared_with_the_default_branch()
    {
        var (client, fake) = Make(r => Path(r) == "/repos/me/tools"
            ? FakeHttp.Json("""{"default_branch":"master"}""")
            : FakeHttp.Json("""{"commits":[{"sha":"a","author":{"login":"me"}}]}"""));
        var counter = new CommitCounter(client, NullLogger<CommitCounter>.Instance);
        var push = Events.Push("1", "me/tools", true, "2026-12-19T19:00:00Z", 10, before: new string('0', 40), head: "new");

        var result = await counter.CountAsync([push], "me", default);

        Assert.Equal(new[] { "a" }, result[10]);
        Assert.Equal("/repos/me/tools/compare/master...new", fake.Requests[1].RequestUri!.AbsolutePath);
    }

    [Fact]
    public async Task A_push_that_cant_be_compared_has_unknown_commits_not_none()
    {
        var (client, _) = Make(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var counter = new CommitCounter(client, NullLogger<CommitCounter>.Instance);

        var result = await counter.CountAsync([Events.Push("1", "me/tools", true, "2026-12-19T19:00:00Z", 10)], "me", default);

        Assert.Null(result[10]);
    }

    [Fact]
    public async Task A_server_error_is_not_remembered_as_no_commits()
    {
        var fail = true;
        var (client, _) = Make(_ => fail
            ? new HttpResponseMessage(HttpStatusCode.BadGateway)
            : FakeHttp.Json("""{"commits":[{"sha":"a","author":{"login":"me"}}]}"""));
        var counter = new CommitCounter(client, NullLogger<CommitCounter>.Instance);
        var push = Events.Push("1", "me/tools", true, "2026-12-19T19:00:00Z", 10);

        await Assert.ThrowsAsync<HttpRequestException>(() => counter.CountAsync([push], "me", default));
        fail = false;
        var result = await counter.CountAsync([push], "me", default);

        Assert.Single(result[10]!);
    }

    [Fact]
    public async Task A_classic_tokens_scopes_are_read_from_its_header()
    {
        var (client, _) = Make(_ =>
        {
            var r = FakeHttp.Json("""{"login":"me"}""");
            r.Headers.Add("X-OAuth-Scopes", "repo, read:user");
            return r;
        });

        var (login, scopes) = await client.GetUserAsync(default);

        Assert.Equal("me", login);
        Assert.True(scopes!.SetEquals(["repo", "read:user"]));
    }

    [Fact]
    public async Task A_fine_grained_token_has_no_scopes_header()
    {
        var (client, _) = Make(_ => FakeHttp.Json("""{"login":"me"}"""));

        Assert.Null((await client.GetUserAsync(default)).Scopes);
    }

    [Fact]
    public async Task A_missing_permission_counts_as_unreadable_but_the_rate_limit_still_fails()
    {
        var limited = false;
        var (client, _) = Make(_ =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.Forbidden);
            if (limited)
                r.Headers.Add("X-RateLimit-Remaining", "0");
            return r;
        });

        Assert.Null(await client.CompareAsync("me/secret", "a", "b", default));
        limited = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => client.CompareAsync("me/secret", "a", "b", default));
    }
}
