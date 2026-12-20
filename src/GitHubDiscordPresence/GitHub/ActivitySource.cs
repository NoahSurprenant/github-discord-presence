using Microsoft.Extensions.Logging;

namespace GitHubDiscordPresence.GitHub;

/// <summary>
/// What the user did on GitHub lately, from sources GitHub keeps current: pushes from the activity of each repository
/// they can push to that had a push in the window (their own, forks included, ones they collaborate on, their
/// organizations'), and merged pull requests from search, in any repository. Each poll lists the repositories by last
/// push (one call) and searches (one call); a repository's activity is read again only when its last push changed.
/// </summary>
public sealed class ActivitySource(GitHubClient github, ILogger<ActivitySource> logger, TimeProvider? time = null)
{
    /// <summary>
    /// A read of a repository's activity this soon after its last push may not have the push yet (GitHub's activity can
    /// lag pushed_at by a moment), so it is read again until one is this far past the push.
    /// </summary>
    public static readonly TimeSpan SettleAfterPush = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, (DateTimeOffset? PushedAt, DateTimeOffset ReadAt, IReadOnlyList<GitHubEvent> Pushes)> _byRepo = [];
    private bool _checked;

    public async Task<IReadOnlyList<GitHubEvent>> GetAsync(string login, DateTimeOffset since, TokenKind kind, CancellationToken ct)
    {
        var repos = await github.GetRecentReposAsync(since, ct);
        if (!_checked)
            await CheckSetupAsync(repos, kind, ct);

        var events = new List<GitHubEvent>();
        foreach (var repo in repos)
        {
            // Read again when there is a new push, or the last read may have been too soon to have it.
            if (!_byRepo.TryGetValue(repo.FullName, out var known) || known.PushedAt != repo.PushedAt
                || known.ReadAt - repo.PushedAt < SettleAfterPush)
            {
                var now = _time.GetUtcNow();
                var read = await github.GetRepoActivityAsync(repo, login, ct);
                if (read is null)
                {
                    // Not readable this time (a passing 403, or gone): nothing kept, so the next poll asks again.
                    _byRepo.Remove(repo.FullName);
                    continue;
                }
                _byRepo[repo.FullName] = known = (repo.PushedAt, now, read);
            }
            events.AddRange(known.Pushes);
        }
        // Forget repositories with nothing in the window.
        foreach (var gone in _byRepo.Keys.Except(repos.Select(r => r.FullName)).ToList())
            _byRepo.Remove(gone);

        events.AddRange(await github.SearchMergedPullRequestsAsync(login, since, ct));
        return events;
    }

    /// <summary>
    /// Once: what this token can't see, logged. A fine-grained token sees only its one owner's repositories (not
    /// organizations'), and without Contents: read can't read their activity or commits.
    /// </summary>
    private async Task CheckSetupAsync(IReadOnlyList<RecentRepo> recent, TokenKind kind, CancellationToken ct)
    {
        _checked = true;
        if (kind != TokenKind.FineGrained)
            return;
        logger.LogInformation(
            "A fine-grained token covers only its owner's repositories: organizations' repositories and other people's are " +
            "read only where public (merged pull requests are found everywhere)");
        if (!await github.SeesPrivateRepositoriesAsync(ct))
        {
            logger.LogWarning(
                "The fine-grained token sees none of your private repositories: if it should, give it Repository access: All " +
                "repositories, with Metadata and Contents read");
            return;
        }
        var privateRepo = recent.FirstOrDefault(r => r.IsPrivate);
        if (privateRepo is not null && !await github.CanReadCommitsAsync(privateRepo.FullName, ct))
            logger.LogWarning(
                "The fine-grained token has no Contents: read, so private pushes don't show (GitHub puts a repository's " +
                "activity and commits under Contents); give it Contents: read");
    }
}
