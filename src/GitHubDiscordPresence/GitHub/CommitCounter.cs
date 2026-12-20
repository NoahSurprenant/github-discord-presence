using Microsoft.Extensions.Logging;

namespace GitHubDiscordPresence.GitHub;

/// <summary>
/// Finds the commits each push brought, by the user. A push event only names the commits on either side of it, so
/// the commits between are asked of the compare API: before...head for an existing branch, default...head for a new
/// one. Commits by other people (master merged into a branch) don't count. A push never changes, so each is asked
/// about once.
/// </summary>
public sealed class CommitCounter(GitHubClient github, ILogger<CommitCounter> logger, TimeProvider? time = null)
{
    /// <summary>How long a push whose commits couldn't be read waits before they are asked for again.</summary>
    public static readonly TimeSpan RetryUnknownAfter = TimeSpan.FromMinutes(15);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<long, IReadOnlyCollection<string>?> _byPush = [];
    private readonly Dictionary<long, DateTimeOffset> _unknownUntil = [];
    private readonly Dictionary<string, string?> _defaultBranches = [];

    /// <summary>
    /// The user's commit SHAs per push, for every push given: empty when none of its commits are theirs (a bot's push
    /// under their account), null when GitHub can't say (a branch force-pushed or deleted since, or no permission).
    /// </summary>
    public async Task<IReadOnlyDictionary<long, IReadOnlyCollection<string>?>> CountAsync(
        IEnumerable<GitHubEvent> pushes, string login, CancellationToken ct)
    {
        var result = new Dictionary<long, IReadOnlyCollection<string>?>();
        foreach (var e in pushes)
        {
            if (e.Push is not { } push)
                continue;
            var now = _time.GetUtcNow();
            // A read answer is kept for good (a push never changes); an unknown one (a passing failure, or no
            // permission) is asked about again after a while.
            if (!_byPush.TryGetValue(push.PushId, out var shas)
                || (shas is null && (!_unknownUntil.TryGetValue(push.PushId, out var retry) || now >= retry)))
            {
                shas = await ReadAsync(e.RepoName, push, login, ct);
                _byPush[push.PushId] = shas;
                if (shas is null)
                    _unknownUntil[push.PushId] = now + RetryUnknownAfter;
                else
                    _unknownUntil.Remove(push.PushId);
            }
            result[push.PushId] = shas;
        }
        // Forget pushes that left the window.
        foreach (var gone in _byPush.Keys.Where(k => !result.ContainsKey(k)).ToList())
        {
            _byPush.Remove(gone);
            _unknownUntil.Remove(gone);
        }
        return result;
    }

    private async Task<IReadOnlyCollection<string>?> ReadAsync(string repo, PushPayload push, string login, CancellationToken ct)
    {
        IReadOnlyList<(string Sha, string? Author)>? commits;
        if (!push.CreatesBranch)
        {
            commits = await github.CompareAsync(repo, push.Before, push.Head, ct);
        }
        else
        {
            var defaultBranch = await DefaultBranchAsync(repo, ct);
            // A new default branch (a new repository) or an unreadable repository: only the head is known.
            if (defaultBranch is null || defaultBranch == push.BranchName)
                commits = await github.GetCommitAsync(repo, push.Head, ct) is { } head ? [head] : null;
            else
                commits = await github.CompareAsync(repo, defaultBranch, push.Head, ct);
        }

        if (commits is null)
        {
            logger.LogDebug("Push {PushId} can't be compared; its commits are unknown", push.PushId);
            return null;
        }
        return commits
            .Where(c => string.Equals(c.Author, login, StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Sha)
            .ToHashSet();
    }

    private async Task<string?> DefaultBranchAsync(string repo, CancellationToken ct)
    {
        if (!_defaultBranches.TryGetValue(repo, out var branch))
            _defaultBranches[repo] = branch = await github.GetDefaultBranchAsync(repo, ct);
        return branch;
    }
}
