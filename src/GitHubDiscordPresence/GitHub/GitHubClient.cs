using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GitHubDiscordPresence.GitHub;

/// <summary>
/// The few GitHub REST calls the presence needs. The HttpClient carries the token and base address. The user's event
/// timeline isn't used: GitHub adds push events to it hours late (36-43 hours on 2026-12-19, against 6 documented),
/// so pushes come from each repository's activity and merges from search, both current.
/// </summary>
public sealed class GitHubClient(HttpClient http, ILogger<GitHubClient>? logger = null, TimeProvider? time = null)
{
    private readonly ILogger _logger = logger ?? NullLogger<GitHubClient>.Instance;
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>How long a repository's visibility is trusted (a public one made private stops showing within this).</summary>
    public static readonly TimeSpan RepoInfoFor = TimeSpan.FromHours(1);

    /// <summary>How long a repository that can't be read (gone, no access) is left alone before asking again.</summary>
    public static readonly TimeSpan UnreadableRepoFor = TimeSpan.FromMinutes(15);

    /// <summary>The most a list or search returns in one page; a full page may mean more weren't read.</summary>
    private const int PageSize = 100;

    public const string ApiBase = "https://api.github.com/";

    /// <summary>Repositories by last push, 100 a page: a day's work never reaches past this many.</summary>
    private const int MaxRepoPages = 5;

    private readonly Dictionary<string, (bool IsPrivate, string? AvatarUrl, DateTimeOffset Until)> _repoInfo = [];
    private readonly Dictionary<string, DateTimeOffset> _unreadableUntil = [];
    private readonly HashSet<string> _warnedCi = [];

    /// <summary>Check runs read for one commit at most (10 pages of 100).</summary>
    private const int MaxCheckRunPages = 10;

    /// <summary>Applies the token and the headers GitHub asks API clients to send.</summary>
    public static void Configure(HttpClient http, string token)
    {
        http.BaseAddress = new Uri(ApiBase);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("github-discord-presence");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
    }

    /// <summary>
    /// The token's own login (the account whose activity is shown) and, for a classic token, its scopes (GitHub's
    /// X-OAuth-Scopes; fine-grained tokens send none). A rejected token throws <see cref="TokenRejectedException"/>.
    /// </summary>
    public async Task<(string Login, IReadOnlySet<string>? Scopes)> GetUserAsync(CancellationToken ct)
    {
        using var response = await http.GetAsync("user", ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new TokenRejectedException("GitHub rejected GITHUB_TOKEN (401): it is wrong, expired or revoked");
        response.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        IReadOnlySet<string>? scopes = response.Headers.TryGetValues("X-OAuth-Scopes", out var values)
            ? string.Join(",", values).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet()
            : null;
        return (doc.RootElement.GetProperty("login").GetString()!, scopes);
    }

    /// <summary>
    /// The repositories the user can push to (their own, ones they collaborate on, their organizations'), newest push
    /// first, back to <paramref name="since"/>. Forks count as their own, so work for other people's projects is in.
    /// </summary>
    public async Task<IReadOnlyList<RecentRepo>> GetRecentReposAsync(DateTimeOffset since, CancellationToken ct)
    {
        var repos = new List<RecentRepo>();
        for (var page = 1; page <= MaxRepoPages; page++)
        {
            using var doc = await GetJsonAsync(
                $"user/repos?sort=pushed&direction=desc&affiliation=owner,collaborator,organization_member&per_page=100&page={page}", ct)
                ?? throw new HttpRequestException("GET /user/repos returned nothing");
            var batch = doc.RootElement.EnumerateArray().Select(r => new RecentRepo(
                r.GetProperty("full_name").GetString()!,
                r.GetProperty("private").GetBoolean(),
                r.GetProperty("owner").GetProperty("avatar_url").GetString(),
                r.TryGetProperty("pushed_at", out var p) && p.ValueKind == JsonValueKind.String ? p.GetDateTimeOffset() : null)).ToList();
            foreach (var r in batch)
                _repoInfo[r.FullName] = (r.IsPrivate, r.AvatarUrl, _time.GetUtcNow() + RepoInfoFor);
            repos.AddRange(batch.Where(r => r.PushedAt >= since));
            if (batch.Count < 100 || batch[^1].PushedAt is not { } last || last < since)
                break;
        }
        return repos;
    }

    /// <summary>
    /// A repository's pushes by <paramref name="login"/> in the last day, from its activity, which GitHub updates as
    /// soon as a push lands (unlike the user's event timeline, whose push events can arrive more than a day late).
    /// Null if the repository can't be read.
    /// </summary>
    public async Task<IReadOnlyList<GitHubEvent>?> GetRepoActivityAsync(RecentRepo repo, string login, CancellationToken ct)
    {
        using var doc = await GetJsonAsync($"repos/{repo.FullName}/activity?actor={Uri.EscapeDataString(login)}&time_period=day&per_page=100", ct);
        if (doc is null)
            return null;
        if (doc.RootElement.GetArrayLength() >= PageSize)
            _logger.LogWarning("{Repo} has {Count} or more pushes by {Login} in a day; older ones aren't counted", repo.FullName, PageSize, login);
        return doc.RootElement.EnumerateArray().Select(a => GitHubEvent.FromRepoActivity(repo, a)).OfType<GitHubEvent>().ToList();
    }

    /// <summary>
    /// The user's pull requests merged since <paramref name="since"/>, in any repository on GitHub (search covers
    /// other people's projects too), each with its repository's visibility and owner's avatar.
    /// </summary>
    public async Task<IReadOnlyList<GitHubEvent>> SearchMergedPullRequestsAsync(string login, DateTimeOffset since, CancellationToken ct)
    {
        var q = $"is:pr author:{login} is:merged merged:>={since.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}";
        using var doc = await GetJsonAsync($"search/issues?q={Uri.EscapeDataString(q)}&sort=updated&order=desc&per_page=100", ct)
            ?? throw new HttpRequestException("search returned nothing");
        var items = doc.RootElement.GetProperty("items");
        if (items.GetArrayLength() >= PageSize)
            _logger.LogWarning("{Count} or more pull requests merged in a day; older ones aren't counted", PageSize);
        var merged = new List<GitHubEvent>();
        foreach (var item in items.EnumerateArray())
        {
            if (!item.TryGetProperty("pull_request", out var pr) || pr.GetProperty("merged_at").ValueKind != JsonValueKind.String)
                continue;
            var repo = item.GetProperty("repository_url").GetString()!.Split("/repos/")[1];
            // A repository we can't read is treated as private: nothing of it is shown.
            var info = await RepoInfoAsync(repo, ct) ?? (IsPrivate: true, AvatarUrl: (string?)null);
            merged.Add(GitHubEvent.MergedPullRequest(repo, !info.IsPrivate, info.AvatarUrl,
                item.GetProperty("number").GetInt32(), pr.GetProperty("merged_at").GetDateTimeOffset()));
        }
        return merged;
    }

    /// <summary>
    /// The CI result of the user's most recently updated pull request, open or merged (one closed without merging is
    /// passed over), in any repository: its head commit's check runs and commit statuses. Null when they have no such
    /// pull request or it has no CI.
    /// </summary>
    public async Task<CiStatus?> GetLatestPullRequestCiAsync(string login, CancellationToken ct)
    {
        var q = $"is:pr author:{login}";
        using var search = await GetJsonAsync($"search/issues?q={Uri.EscapeDataString(q)}&sort=updated&order=desc&per_page=10", ct)
            ?? throw new HttpRequestException("search returned nothing");
        var item = search.RootElement.GetProperty("items").EnumerateArray().FirstOrDefault(i =>
            i.GetProperty("state").GetString() == "open"
            || (i.TryGetProperty("pull_request", out var p) && p.TryGetProperty("merged_at", out var m) && m.ValueKind == JsonValueKind.String));
        if (item.ValueKind != JsonValueKind.Object)
            return null;
        var repo = item.GetProperty("repository_url").GetString()!.Split("/repos/")[1];
        var number = item.GetProperty("number").GetInt32();

        using var pull = await GetJsonAsync($"repos/{repo}/pulls/{number}", ct);
        var sha = pull?.RootElement.GetProperty("head").GetProperty("sha").GetString();
        if (sha is null)
        {
            WarnOnce("pull requests", repo);
            return null;
        }
        var runs = await CheckRunsAsync(repo, sha, ct);
        using var combined = await GetJsonAsync($"repos/{repo}/commits/{sha}/status", ct);
        if (combined is null)
            WarnOnce("commit statuses", repo);
        // The combined status reads "pending" when there are no statuses at all: only the individual ones count.
        var statuses = combined?.RootElement.GetProperty("statuses").EnumerateArray()
            .Select(s => s.GetProperty("state").GetString() ?? "").ToList() ?? [];
        if (CiStatus.Combine(runs, statuses) is not { } state)
            return null;

        // A repository we can't read is treated as private: nothing of it is shown.
        var info = await RepoInfoAsync(repo, ct) ?? (IsPrivate: true, AvatarUrl: (string?)null);
        return new CiStatus(state, repo, !info.IsPrivate, info.AvatarUrl, number);
    }

    /// <summary>Every check run of a commit, a page of 100 at a time (a big matrix build has more than one page).</summary>
    private async Task<List<(string Status, string? Conclusion)>> CheckRunsAsync(string repo, string sha, CancellationToken ct)
    {
        var runs = new List<(string Status, string? Conclusion)>();
        for (var page = 1; page <= MaxCheckRunPages; page++)
        {
            using var doc = await GetJsonAsync($"repos/{repo}/commits/{sha}/check-runs?per_page={PageSize}&page={page}", ct);
            if (doc is null)
            {
                WarnOnce("check runs", repo);
                break;
            }
            var batch = doc.RootElement.GetProperty("check_runs").EnumerateArray()
                .Select(c => (c.GetProperty("status").GetString() ?? "",
                    c.TryGetProperty("conclusion", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null))
                .ToList();
            runs.AddRange(batch);
            var total = doc.RootElement.TryGetProperty("total_count", out var t) ? t.GetInt32() : runs.Count;
            if (batch.Count < PageSize || runs.Count >= total)
                break;
        }
        return runs;
    }

    /// <summary>
    /// Once per kind: a CI read the token isn't allowed (a fine-grained token without Checks, Commit statuses or Pull
    /// requests read), so the icon may be missing or not tell the whole story for private repositories.
    /// </summary>
    private void WarnOnce(string what, string repo)
    {
        if (_warnedCi.Add(what))
            _logger.LogWarning("Can't read the {What} of {Repo}'s latest pull request; the CI icon may be missing or incomplete " +
                "(a fine-grained token needs Pull requests, Checks and Commit statuses read)", what, repo);
    }

    /// <summary>
    /// A repository's visibility and owner's avatar, from the repository list or asked once. A failed lookup (gone, no
    /// access, or GitHub's secondary rate limit, which also answers 403) isn't remembered: it is asked again next time.
    /// </summary>
    private async Task<(bool IsPrivate, string? AvatarUrl)?> RepoInfoAsync(string repo, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        if (_repoInfo.TryGetValue(repo, out var known) && now < known.Until)
            return (known.IsPrivate, known.AvatarUrl);
        if (_unreadableUntil.TryGetValue(repo, out var until) && now < until)
            return null;
        using var response = await http.GetAsync($"repos/{repo}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            _unreadableUntil[repo] = now + UnreadableRepoFor; // gone or no access: ask again in a while, not every poll
            return null;
        }
        if (!response.IsSuccessStatusCode)
            return null; // a passing failure (the secondary rate limit's 403): hidden this time, asked again next poll
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var info = (doc.RootElement.GetProperty("private").GetBoolean(), doc.RootElement.GetProperty("owner").GetProperty("avatar_url").GetString());
        _repoInfo[repo] = (info.Item1, info.Item2, now + RepoInfoFor);
        _unreadableUntil.Remove(repo);
        return info;
    }

    /// <summary>Whether the token can see any private repository at all (for the fine-grained setup check).</summary>
    public async Task<bool> SeesPrivateRepositoriesAsync(CancellationToken ct)
    {
        using var doc = await GetJsonAsync("user/repos?visibility=private&per_page=1", ct);
        return doc is not null && doc.RootElement.EnumerateArray().Any(r => r.GetProperty("private").GetBoolean());
    }

    /// <summary>Whether the token can read <paramref name="repo"/>'s commits (Contents: read, for a fine-grained token).</summary>
    public async Task<bool> CanReadCommitsAsync(string repo, CancellationToken ct)
    {
        using var response = await http.GetAsync($"repos/{repo}/commits?per_page=1", ct);
        return response.IsSuccessStatusCode;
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

    /// <summary>
    /// The response's JSON, or null for a 404 or 422 (gone, or never comparable) and for a 403 that isn't the rate
    /// limit (a fine-grained token without the permission). Other failures throw.
    /// </summary>
    private async Task<JsonDocument?> GetJsonAsync(string path, CancellationToken ct)
    {
        using var response = await http.GetAsync(path, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity)
            return null;
        if (response.StatusCode == HttpStatusCode.Forbidden && !IsRateLimited(response))
            return null;
        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
    }

    private static bool IsRateLimited(HttpResponseMessage response) =>
        response.Headers.TryGetValues("X-RateLimit-Remaining", out var values) && values.FirstOrDefault() == "0";
}

/// <summary>GitHub refused the token itself: a setup error, not an outage, so the service stops.</summary>
public sealed class TokenRejectedException(string message) : Exception(message);

