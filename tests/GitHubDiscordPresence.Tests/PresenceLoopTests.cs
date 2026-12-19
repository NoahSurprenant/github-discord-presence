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
        Func<HttpResponseMessage> discord, Func<HttpRequestMessage, HttpResponseMessage?>? github = null)
    {
        var fake = new FakeHttp(r =>
        {
            if (r.RequestUri!.Host == "discord.com")
                return discord();
            if (github?.Invoke(r) is { } answer)
                return answer;
            return r.RequestUri.AbsolutePath switch
            {
                "/user" => FakeHttp.Json("""{"login":"me"}"""),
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
            gh,
            new CommitCounter(gh, NullLogger<CommitCounter>.Instance),
            new DiscordAuth(new HttpClient(fake), 1234, _time, NullLogger<DiscordAuth>.Instance),
            store,
            _display,
            _time,
            NullLogger<PresenceLoop>.Instance);
        return (loop, fake, store);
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
