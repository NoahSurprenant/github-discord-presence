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

    /// <summary>
    /// GitHub answers normally (one public repository pushed to at 19:55, one commit of the user's, no merges);
    /// Discord's token endpoint by <paramref name="discord"/>.
    /// </summary>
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
                "/user/repos" => FakeHttp.Json(Events.Array(Events.RepoJson("me/tools", false, "2026-12-19T19:55:00Z"))),
                "/repos/me/tools/activity" => FakeHttp.Json(Events.Array(Events.ActivityJson(10, "push", "2026-12-19T19:55:00Z"))),
                "/search/issues" => FakeHttp.Json("""{"items":[]}"""),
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
            new ActivitySource(gh, NullLogger<ActivitySource>.Instance),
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
    public async Task Pushes_and_merges_show_from_repositories_and_search_but_a_bots_push_does_not()
    {
        var (loop, _, store) = Make(() => FakeHttp.Json("{}"), r => r.RequestUri!.AbsolutePath switch
        {
            "/user/repos" => FakeHttp.Json(Events.Array(
                Events.RepoJson("me/homelab", true, "2026-12-19T19:59:00Z", "Shell"),
                Events.RepoJson("me/secret-project", true, "2026-12-19T19:58:00Z"),
                Events.RepoJson("me/tools", false, "2026-12-19T19:55:00Z"))),
            // Image Updater's digest bump, pushed under the user's account: none of its commits are the user's.
            "/repos/me/homelab/activity" => FakeHttp.Json(Events.Array(Events.ActivityJson(30, "push", "2026-12-19T19:59:00Z", "c1", "c2"))),
            "/repos/me/homelab/compare/c1...c2" => FakeHttp.Json("""{"commits":[{"sha":"bot","author":null}]}"""),
            "/repos/me/secret-project/activity" => FakeHttp.Json(Events.Array(Events.ActivityJson(20, "push", "2026-12-19T19:58:00Z", "s1", "s2"))),
            "/repos/me/secret-project/compare/s1...s2" => FakeHttp.Json("""{"commits":[{"sha":"x","author":{"login":"me"}},{"sha":"y","author":{"login":"me"}}]}"""),
            "/search/issues" => FakeHttp.Json("{\"items\":" + Events.Array(Events.SearchItemJson("someone/upstream", 7, "2026-12-19T19:00:00Z")) + "}"),
            "/repos/someone/upstream" => FakeHttp.Json("""{"private":false,"language":"Rust","owner":{"avatar_url":"https://avatars.example/someone"}}"""),
            // The pull request changed TypeScript mostly, in a Rust repository
            "/repos/someone/upstream/pulls/7/files" => FakeHttp.Json("""[{"filename":"web/app.ts","changes":40},{"filename":"src/lib.rs","changes":5},{"filename":"README.md","changes":90}]"""),
            _ => null,
        });
        store.Save(new TokenSet("at", "rt", _time.GetUtcNow().AddDays(7)));
        await loop.SignInAsync(default);

        var shown = new List<PresenceCard>();
        for (var i = 0; i < 3; i++)
        {
            await loop.TurnAsync(default);
            shown.Add(_display.Shown[^1]!);
        }

        Assert.Equal("3 commits · 2 repos · last 24h", shown[0].Details);
        Assert.Equal("Pushed to a private repo", shown[0].State); // not homelab's bot push at 19:59
        Assert.Contains(shown, c => c.Details == "1 pull request merged · last 24h" && c.State == "Merged: upstream #7");
        // The merged pull request is mostly TypeScript (Markdown doesn't count); the private repository's language isn't shown
        Assert.Contains(shown, c => c.State == "Merged: upstream #7" && c.SmallText == "Pull request: mostly TypeScript" && c.SmallImageUrl!.EndsWith("/lang-typescript.png"));
        Assert.Null(shown[0].SmallImageUrl);
    }

    [Fact]
    public async Task A_commit_whose_files_cant_be_read_isnt_asked_again_every_poll()
    {
        // The latest push's head commit ("bbb") answers 404: the card shows the repository's language, and the commit is
        // asked again only after a while.
        var (loop, http, store) = Make(() => FakeHttp.Json("{}"), r => r.RequestUri!.AbsolutePath == "/repos/me/tools/commits/bbb"
            ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
            : null);
        store.Save(new TokenSet("at", "rt", _time.GetUtcNow().AddDays(7)));
        await loop.SignInAsync(default);
        int Asked() => http.Requests.Count(r => r.RequestUri!.AbsolutePath == "/repos/me/tools/commits/bbb");

        await loop.TurnAsync(default);
        _time.Advance(TimeSpan.FromMinutes(5));
        await loop.TurnAsync(default);
        Assert.Equal(1, Asked());

        _time.Advance(TimeSpan.FromMinutes(11));
        await loop.TurnAsync(default);
        Assert.Equal(2, Asked());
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

        Assert.Equal("Pushed to tools", _display.Shown[^1]!.State);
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
