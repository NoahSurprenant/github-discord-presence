using System.Net;
using GitHubDiscordPresence.Discord;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace GitHubDiscordPresence.Tests;

public class DiscordAuthTests
{
    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-19T20:00:00Z"));

    private DiscordAuth Make(FakeHttp fake) => new(new HttpClient(fake), 1234, _time, NullLogger<DiscordAuth>.Instance);

    [Fact]
    public async Task Device_sign_in_waits_for_approval_then_returns_the_tokens()
    {
        var polls = 0;
        var fake = new FakeHttp(r => r.RequestUri!.AbsolutePath.EndsWith("/device/authorize")
            ? FakeHttp.Json("""{"device_code":"dev","user_code":"ABCD1234","verification_uri":"https://discord.com/activate","expires_in":300,"interval":5}""")
            : ++polls < 3
                ? FakeHttp.Json("""{"error":"authorization_pending"}""", HttpStatusCode.BadRequest)
                : FakeHttp.Json("""{"access_token":"at","refresh_token":"rt","expires_in":604800,"token_type":"Bearer"}"""));

        var signIn = Make(fake).SignInAsync(default);
        while (!signIn.IsCompleted)
        {
            _time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(1);
        }
        var tokens = await signIn;

        Assert.Equal("at", tokens.AccessToken);
        Assert.Equal("rt", tokens.RefreshToken);
        Assert.Equal(3, polls);
        Assert.Contains("client_id=1234", fake.Bodies[0]);
        Assert.Contains("scope=openid+sdk.social_layer_presence", fake.Bodies[0]);
        Assert.Contains("device_code=dev", fake.Bodies[1]);
        Assert.DoesNotContain("client_secret", string.Join("", fake.Bodies));
    }

    [Fact]
    public async Task Waiting_for_a_sign_in_leaves_a_marker_until_it_is_approved()
    {
        var marker = Path.Combine(Path.GetTempPath(), "presence-sign-in-" + Guid.NewGuid().ToString("N"));
        var polls = 0;
        var fake = new FakeHttp(r => r.RequestUri!.AbsolutePath.EndsWith("/device/authorize")
            ? FakeHttp.Json("""{"device_code":"dev","user_code":"ABCD1234","verification_uri":"https://discord.com/activate","verification_uri_complete":"https://discord.com/activate?user_code=ABCD1234","expires_in":300,"interval":5}""")
            : ++polls < 3
                ? FakeHttp.Json("""{"error":"authorization_pending"}""", HttpStatusCode.BadRequest)
                : FakeHttp.Json("""{"access_token":"at","refresh_token":"rt","expires_in":604800}"""));
        var auth = new DiscordAuth(new HttpClient(fake), 1234, _time, NullLogger<DiscordAuth>.Instance, signInMarker: marker);

        var signIn = auth.SignInAsync(default);
        // The pod reads not ready while this file exists, which is what alerts the owner.
        for (var i = 0; i < 200 && !File.Exists(marker); i++)
            await Task.Delay(10);
        Assert.True(File.Exists(marker));
        Assert.Contains("https://discord.com/activate?user_code=ABCD1234", File.ReadAllText(marker));
        while (!signIn.IsCompleted)
        {
            _time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(1);
        }
        await signIn;

        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task A_passing_server_error_keeps_polling_the_same_code()
    {
        var polls = 0;
        var fake = new FakeHttp(r => r.RequestUri!.AbsolutePath.EndsWith("/device/authorize")
            ? FakeHttp.Json("""{"device_code":"dev","user_code":"ABCD1234","verification_uri":"https://discord.com/activate","expires_in":300,"interval":5}""")
            : ++polls == 1
                ? new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html>") }
                : FakeHttp.Json("""{"access_token":"at","refresh_token":"rt","expires_in":604800}"""));

        var signIn = Make(fake).SignInAsync(default);
        while (!signIn.IsCompleted)
        {
            _time.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(1);
        }
        await signIn;

        // The user is typing the first code: no second one.
        Assert.Single(fake.Requests, r => r.RequestUri!.AbsolutePath.EndsWith("/device/authorize"));
    }

    [Fact]
    public async Task Refreshing_returns_the_new_tokens_and_their_expiry()
    {
        var fake = new FakeHttp(_ => FakeHttp.Json("""{"access_token":"at2","refresh_token":"rt2","expires_in":604800}"""));

        var tokens = await Make(fake).RefreshAsync("rt", default);

        Assert.Equal(new TokenSet("at2", "rt2", _time.GetUtcNow().AddDays(7)), tokens);
        Assert.Contains("grant_type=refresh_token", fake.Bodies[0]);
        Assert.Contains("refresh_token=rt", fake.Bodies[0]);
    }

    [Fact]
    public async Task A_refused_refresh_token_asks_for_a_new_sign_in()
    {
        var fake = new FakeHttp(_ => FakeHttp.Json("""{"error":"invalid_grant"}""", HttpStatusCode.BadRequest));

        await Assert.ThrowsAsync<SignInRequiredException>(() => Make(fake).RefreshAsync("rt", default));
    }

    [Fact]
    public async Task An_outage_while_refreshing_keeps_the_sign_in()
    {
        var fake = new FakeHttp(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("<html>") });

        await Assert.ThrowsAsync<HttpRequestException>(() => Make(fake).RefreshAsync("rt", default));
    }
}
