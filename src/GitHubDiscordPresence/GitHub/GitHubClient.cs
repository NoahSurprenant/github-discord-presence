using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace GitHubDiscordPresence.GitHub;

/// <summary>The few GitHub REST calls the presence needs. The HttpClient carries the token and base address.</summary>
public sealed class GitHubClient(HttpClient http)
{
    public const string ApiBase = "https://api.github.com/";

    /// <summary>The events API keeps the last 300 events; more pages than this would only reach older days.</summary>
    private const int MaxPages = 3;

    private string? _etag;
    private IReadOnlyList<GitHubEvent> _events = [];

    /// <summary>Applies the token and the headers GitHub asks API clients to send.</summary>
    public static void Configure(HttpClient http, string token)
    {
        http.BaseAddress = new Uri(ApiBase);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("github-discord-presence");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    }

    /// <summary>The token's own login: the account whose events are shown.</summary>
    public async Task<string> GetLoginAsync(CancellationToken ct)
    {
        using var doc = await GetJsonAsync("user", ct) ?? throw new InvalidOperationException("GET /user returned nothing");
        return doc.RootElement.GetProperty("login").GetString()!;
    }

    /// <summary>
    /// The user's events back to <paramref name="since"/>, newest first. Signed in as the user, private repositories'
    /// events are included and marked not public. The first page is asked for with its last ETag, so an unchanged
    /// timeline costs nothing against the rate limit; <see cref="EventsPage.PollInterval"/> is GitHub's own
    /// X-Poll-Interval, which clients are asked to obey.
    /// </summary>
    public async Task<EventsPage> GetEventsAsync(string login, DateTimeOffset since, CancellationToken ct)
    {
        var events = new List<GitHubEvent>();
        TimeSpan? poll = null;
        string? etag = null;
        for (var page = 1; page <= MaxPages; page++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"users/{Uri.EscapeDataString(login)}/events?per_page=100&page={page}");
            if (page == 1 && _etag is not null)
                request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(_etag));
            using var response = await http.SendAsync(request, ct);
            if (page == 1)
                poll = PollInterval(response);
            if (page == 1 && response.StatusCode == HttpStatusCode.NotModified)
                return new EventsPage(_events, poll, Changed: false);
            response.EnsureSuccessStatusCode();
            if (page == 1)
                etag = response.Headers.ETag?.ToString();

            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var batch = doc.RootElement.EnumerateArray().Select(GitHubEvent.Parse).ToList();
            events.AddRange(batch);
            if (batch.Count < 100 || batch[^1].CreatedAt < since)
                break;
        }
        // Only once every page arrived: a 304 for this ETag must mean these events.
        _etag = etag;
        _events = events;
        return new EventsPage(events, poll, Changed: true);
    }

    /// <summary>The repository's default branch, or null if the repository can't be read.</summary>
    public async Task<string?> GetDefaultBranchAsync(string repo, CancellationToken ct)
    {
        using var doc = await GetJsonAsync($"repos/{repo}", ct);
        return doc?.RootElement.GetProperty("default_branch").GetString();
    }

    /// <summary>
    /// The commits in <paramref name="head"/> that <paramref name="baseRef"/> doesn't have, as (sha, author login)
    /// pairs (up to 250, which the unpaged response lists; per_page would page them 100 at a time), or null if GitHub can't compare them any more (a branch force-pushed or deleted since).
    /// </summary>
    public async Task<IReadOnlyList<(string Sha, string? Author)>?> CompareAsync(string repo, string baseRef, string head, CancellationToken ct)
    {
        using var doc = await GetJsonAsync($"repos/{repo}/compare/{Uri.EscapeDataString(baseRef)}...{Uri.EscapeDataString(head)}", ct);
        if (doc is null)
            return null;
        return doc.RootElement.GetProperty("commits").EnumerateArray()
            .Select(c => (c.GetProperty("sha").GetString()!, AuthorLogin(c)))
            .ToList();
    }

    /// <summary>One commit's (sha, author login), or null if it can't be read.</summary>
    public async Task<(string Sha, string? Author)?> GetCommitAsync(string repo, string sha, CancellationToken ct)
    {
        using var doc = await GetJsonAsync($"repos/{repo}/commits/{Uri.EscapeDataString(sha)}", ct);
        return doc is null ? null : (doc.RootElement.GetProperty("sha").GetString()!, AuthorLogin(doc.RootElement));
    }

    private static string? AuthorLogin(JsonElement commit) =>
        commit.TryGetProperty("author", out var a) && a.ValueKind == JsonValueKind.Object ? a.GetProperty("login").GetString() : null;

    /// <summary>The response's JSON, null for a 404 or 422 (gone, or never comparable). Other failures throw.</summary>
    private async Task<JsonDocument?> GetJsonAsync(string path, CancellationToken ct)
    {
        using var response = await http.GetAsync(path, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity)
            return null;
        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
    }

    private static TimeSpan? PollInterval(HttpResponseMessage response) =>
        response.Headers.TryGetValues("X-Poll-Interval", out var values) && int.TryParse(values.FirstOrDefault(), out var seconds)
            ? TimeSpan.FromSeconds(seconds)
            : null;
}

/// <summary>The timeline, whether it changed since the last call, and how long GitHub asks clients to wait.</summary>
public sealed record EventsPage(IReadOnlyList<GitHubEvent> Events, TimeSpan? PollInterval, bool Changed);
