using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace GitHubDiscordPresence.Discord;

/// <summary>An OAuth2 access token for the user, the refresh token that renews it, and when the access token expires.</summary>
public sealed record TokenSet(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt);

/// <summary>Discord refused a refresh token (revoked, or the app was removed from the account): sign in again.</summary>
public sealed class SignInRequiredException(string message) : Exception(message);

/// <summary>
/// Signs the user in without a browser on this machine, by OAuth2's device flow, as consoles do: the user opens
/// discord.com/activate on any device and enters the code logged here. The app must be a Public Client (no secret
/// to keep). The presence scope is all it asks for.
/// While a sign-in waits, <paramref name="signInMarker"/> (if given) holds the link, so a readiness probe can tell the
/// cluster that the owner has something to approve.
/// </summary>
public sealed class DiscordAuth(
    HttpClient http, ulong applicationId, TimeProvider time, ILogger<DiscordAuth> logger, string? signInMarker = null)
{
    public const string ApiBase = "https://discord.com/api/v10/";
    public const string Scopes = "openid sdk.social_layer_presence";

    /// <summary>Asks for a device code, logs where to enter it, and waits for the user to approve it.</summary>
    public async Task<TokenSet> SignInAsync(CancellationToken ct)
    {
        try
        {
            return await WaitForSignInAsync(ct);
        }
        finally
        {
            // Signed in, cancelled or failed: nothing is waiting any more.
            if (signInMarker is not null)
                File.Delete(signInMarker);
        }
    }

    private async Task<TokenSet> WaitForSignInAsync(CancellationToken ct)
    {
        while (true)
        {
            var code = await PostAsync<DeviceCodeResponse>("oauth2/device/authorize", new()
            {
                ["client_id"] = applicationId.ToString(),
                ["scope"] = Scopes,
            }, ct);
            logger.LogWarning(
                "Discord sign-in needed: open {Url} (or discord.com/activate and enter {Code}) within {Minutes} minutes",
                code.VerificationUriComplete ?? code.VerificationUri, code.UserCode, code.ExpiresIn / 60);
            if (signInMarker is not null)
                File.WriteAllText(signInMarker, (code.VerificationUriComplete ?? code.VerificationUri) + "\n");

            var deadline = time.GetUtcNow().AddSeconds(code.ExpiresIn);
            var interval = TimeSpan.FromSeconds(Math.Max(code.Interval, 1));
            while (time.GetUtcNow() < deadline)
            {
                await Task.Delay(interval, time, ct);
                TokenSet? token;
                string? error;
                try
                {
                    (token, error) = await TryPostAsync("oauth2/token", new()
                    {
                        ["client_id"] = applicationId.ToString(),
                        ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                        ["device_code"] = code.DeviceCode,
                    }, ct);
                }
                catch (HttpRequestException e)
                {
                    (token, error) = (null, e.Message);
                }
                if (token is not null)
                {
                    logger.LogInformation("Signed in to Discord");
                    return token;
                }
                if (error == "slow_down")
                    interval += TimeSpan.FromSeconds(5);
                // Only an answer about this code ends it; anything else (a 502, a 429) is passing, and the user may
                // be typing this code right now.
                if (error is "access_denied" or "expired_token" or "invalid_grant")
                {
                    logger.LogWarning("The Discord sign-in ended ({Error}); asking again", error);
                    break;
                }
                if (error is not ("authorization_pending" or "slow_down"))
                    logger.LogWarning("Polling the Discord sign-in failed ({Error}); trying again", error);
            }
        }
    }

    /// <summary>A new access token (and refresh token, which Discord may rotate) from the refresh token.</summary>
    public async Task<TokenSet> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        var (token, error) = await TryPostAsync("oauth2/token", new()
        {
            ["client_id"] = applicationId.ToString(),
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
        }, ct);
        return token ?? (error == "invalid_grant"
            ? throw new SignInRequiredException("Discord no longer accepts the refresh token")
            : throw new HttpRequestException($"Refreshing the Discord token failed: {error}"));
    }

    private async Task<(TokenSet? Token, string? Error)> TryPostAsync(string path, Dictionary<string, string> form, CancellationToken ct)
    {
        using var response = await http.PostAsync(ApiBase + path, new FormUrlEncodedContent(form), ct);
        if (response.IsSuccessStatusCode)
        {
            var t = await response.Content.ReadFromJsonAsync<TokenResponse>(ct) ?? throw new JsonException("empty token response");
            return (new TokenSet(t.AccessToken, t.RefreshToken, time.GetUtcNow().AddSeconds(t.ExpiresIn)), null);
        }
        // OAuth2 errors are 4xx with {"error": "..."}; anything else (5xx, an HTML page) is reported by status.
        try
        {
            var e = await response.Content.ReadFromJsonAsync<ErrorResponse>(ct);
            if (e?.Error is { } error)
                return (null, error);
        }
        catch (JsonException)
        {
        }
        return (null, $"HTTP {(int)response.StatusCode}");
    }

    private async Task<T> PostAsync<T>(string path, Dictionary<string, string> form, CancellationToken ct)
    {
        using var response = await http.PostAsync(ApiBase + path, new FormUrlEncodedContent(form), ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"POST {path} failed: HTTP {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(ct)}");
        return await response.Content.ReadFromJsonAsync<T>(ct) ?? throw new JsonException($"empty response from {path}");
    }

    private sealed record DeviceCodeResponse(
        [property: JsonPropertyName("device_code")] string DeviceCode,
        [property: JsonPropertyName("user_code")] string UserCode,
        [property: JsonPropertyName("verification_uri")] string VerificationUri,
        [property: JsonPropertyName("verification_uri_complete")] string? VerificationUriComplete,
        [property: JsonPropertyName("expires_in")] int ExpiresIn,
        [property: JsonPropertyName("interval")] int Interval);

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("refresh_token")] string RefreshToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);

    private sealed record ErrorResponse([property: JsonPropertyName("error")] string? Error);
}
