using System.Net;
using GitHubDiscordPresence.Discord;
using GitHubDiscordPresence.GitHub;
using GitHubDiscordPresence.Presence;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace GitHubDiscordPresence.Tests;

public sealed class PresenceLoopTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-19T20:00:00Z"));
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "presence-loop-" + Guid.NewGuid().ToString("N"));
    private readonly FakeDisplay _display = new();

    private sealed class FakeDisplay : IPresenceDisplay
    {
        public List<string> Tokens { get; } = [];
        public List<PresenceCard?> Shown { get; } = [];
        public void Start() { }
        public void SetToken(string accessToken) => Tokens.Add(accessToken);
        public void Show(PresenceCard? card) => Shown.Add(card);
    }

    /// <summary>GitHub answers normally (one push of one commit); Discord's token endpoint by <paramref name="discord"/>.</summary>
    private (PresenceLoop Loop, FakeHttp Http, TokenStore Store) Make(
        Func<HttpResponseMessage> discord, Func<HttpRequestMessage, HttpResponseMessage?>? github = null, string token = "ghp_classic")
    {
        var fake = new FakeHttp(r =>
        {
            if (r.RequestUri!.Host == "discord.com")
                return discord();
            if (github?.Invoke(r) is { } answer)
                return answer;
            return r.RequestUri.AbsolutePath switch
            {
                "/user" => WithScopes(FakeHttp.Json("""{"login":"me"}"""), "repo, read:user"),
                "/users/me/events" => FakeHttp.Json(Events.Array(Events.Push("1", "me/tools", true, "2026-12-19T19:55:00Z", 10))),
                _ => FakeHttp.Json("""{"commits":[{"sha":"a","author":{"login":"me"}}]}"""),
            };
        });
        var http = new HttpClient(fake);
        GitHubClient.Configure(http, "token");
        var gh = new GitHubClient(http);
        var store = new TokenStore(_dir);
        var loop = new PresenceLoop(
            new PresenceOptions(),
            token,
            gh,
            new CommitCounter(gh, NullLogger<CommitCounter>.Instance),
            new PrivateRepoActivity(gh, _time, NullLogger<PrivateRepoActivity>.Instance),
            new DiscordAuth(new HttpClient(fake), 1234, _time, NullLogger<DiscordAuth>.Instance),
            store,
            _display,
            _time,
            NullLogger<PresenceLoop>.Instance);
        return (loop, fake, store);
    }

    private static HttpResponseMessage WithScopes(HttpResponseMessage r, string scopes)
    {
        r.Headers.Add("X-OAuth-Scopes", scopes);
        return r;
    }

    [Fact]
    public async Task A_fine_grained_token_reads_private_repositories_one_by_one()
    {
        var (loop, http, store) = Make(() => FakeHttp.Json("{}"), r => r.RequestUri!.AbsolutePath switch
        {
            // A fine-grained token: no scopes header, and a timeline without private events.
            "/user" => FakeHttp.Json("""{"login":"me"}"""),
            "/user/repos" => FakeHttp.Json("""[{"full_name":"me/secret-project"}]"""),
            "/repos/me/secret-project/activity" => FakeHttp.Json("""
                [{"id":7,"before":"aaa","after":"bbb","ref":"refs/heads/main","timestamp":"2026-12-19T19:58:00Z","activity_type":"push","actor":{"login":"me"}}]
                """),
            "/repos/me/secret-project/compare/aaa...bbb" => FakeHttp.Json("""{"commits":[{"sha":"x","author":{"login":"me"}},{"sha":"y","author":{"login":"me"}}]}"""),
            _ => null,
        }, token: "github_pat_fine");
        store.Save(new TokenSet("at", "rt", _time.GetUtcNow().AddDays(7)));
        await loop.SignInAsync(default);

        await loop.TurnAsync(default);

        var card = _display.Shown[^1]!;
        Assert.Equal("3 commits · 2 repos · last 24h", card.Details);
        Assert.Equal("Pushed to a private repo · 2m ago", card.State);
        Assert.Contains(http.Requests, r => r.RequestUri!.Query.Contains("actor=me") && r.RequestUri.AbsolutePath.EndsWith("/activity"));

        // The repository list and activity aren't asked for every poll.
        var activityCalls = http.Requests.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/activity"));
        _time.Advance(TimeSpan.FromMinutes(1));
        await loop.TurnAsync(default);
        Assert.Equal(activityCalls, http.Requests.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/activity")));
    }

    [Fact]
    public async Task A_classic_token_never_reads_repositories_one_by_one()
    {
        var (loop, http, store) = Make(() => FakeHttp.Json("{}"));
        store.Save(new TokenSet("at", "rt", _time.GetUtcNow().AddDays(7)));
        await loop.SignInAsync(default);

        await loop.TurnAsync(default);

        Assert.DoesNotContain(http.Requests, r => r.RequestUri!.AbsolutePath is "/user/repos" || r.RequestUri.AbsolutePath.EndsWith("/activity"));
    }

    [Fact]
    public async Task A_rejected_token_stops_the_service()
    {
        var (loop, _, store) = Make(() => FakeHttp.Json("{}"), _ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        store.Save(new TokenSet("at", "rt", _time.GetUtcNow().AddDays(7)));
        await loop.SignInAsync(default);

        await Assert.ThrowsAsync<TokenRejectedException>(() => loop.TurnAsync(default));
    }

    private int DiscordCalls(FakeHttp http) => http.Requests.Count(r => r.RequestUri!.Host == "discord.com");

    [Fact]
    public async Task A_Discord_outage_while_renewing_never_stops_the_GitHub_polls()
    {
        var (loop, http, store) = Make(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("<html>") });
        store.Save(new TokenSet("old", "rt", _time.GetUtcNow().AddHours(12))); // due for renewal
        await loop.SignInAsync(default);

        await loop.TurnAsync(default);

        Assert.Equal("Pushed to tools · 5m ago", _display.Shown[^1]!.State);
        Assert.Equal(1, DiscordCalls(http));

        // Not every turn: the next try waits.
        _time.Advance(TimeSpan.FromSeconds(20));
        await loop.TurnAsync(default);
        Assert.Equal(1, DiscordCalls(http));
        Assert.NotNull(_display.Shown[^1]);

        _time.Advance(PresenceLoop.RetryAfterError);
        await loop.TurnAsync(default);
        Assert.Equal(2, DiscordCalls(http));
    }

    [Fact]
    public async Task A_renewed_token_is_kept_and_handed_to_Discord()
    {
        var (loop, _, store) = Make(() => FakeHttp.Json("""{"access_token":"new","refresh_token":"rt2","expires_in":604800}"""));
        store.Save(new TokenSet("old", "rt", _time.GetUtcNow().AddHours(12)));
        await loop.SignInAsync(default);

        await loop.TurnAsync(default);

        Assert.Equal(new[] { "old", "new" }, _display.Tokens);
        Assert.Equal("rt2", store.Load()!.RefreshToken);
    }

    [Fact]
    public async Task GitHub_down_at_start_is_retried_instead_of_stopping_the_service()
    {
        var down = true;
        var (loop, _, store) = Make(
            () => FakeHttp.Json("{}"),
            r => down ? new HttpResponseMessage(HttpStatusCode.BadGateway) : null);
        store.Save(new TokenSet("at", "rt", _time.GetUtcNow().AddDays(7)));
        await loop.SignInAsync(default);

        await loop.TurnAsync(default);
        Assert.Null(_display.Shown[^1]);

        down = false;
        _time.Advance(PresenceLoop.RetryAfterError);
        await loop.TurnAsync(default);
        Assert.Equal("1 commit · 1 repo · last 24h", _display.Shown[^1]!.Details);
    }

    [Fact]
    public async Task Kept_tokens_mean_no_new_sign_in()
    {
        var (loop, http, store) = Make(() => throw new InvalidOperationException("no Discord call expected"));
        store.Save(new TokenSet("at", "rt", _time.GetUtcNow().AddDays(7)));

        await loop.SignInAsync(default);

        Assert.Equal(new[] { "at" }, _display.Tokens);
        Assert.Equal(0, DiscordCalls(http));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }
}
