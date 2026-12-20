using GitHubDiscordPresence.Activity;
using GitHubDiscordPresence.Discord;
using GitHubDiscordPresence.GitHub;
using GitHubDiscordPresence.Presence;
using Microsoft.Extensions.Logging;

namespace GitHubDiscordPresence;

/// <summary>Where the presence goes: the Discord session, or a fake in tests.</summary>
public interface IPresenceDisplay
{
    void Start();

    void SetToken(string accessToken);

    void Show(PresenceCard? card);
}

/// <summary>
/// One turn at a time: renews the Discord token when it is due, polls GitHub when GitHub allows, and shows the next
/// card. Each of the three fails on its own: a Discord outage never stops the GitHub polls, and the other way round;
/// a failed step waits <see cref="RetryAfterError"/> before trying again and the last presence stays up meanwhile.
/// </summary>
public sealed class PresenceLoop(
    PresenceOptions options,
    string githubToken,
    GitHubClient github,
    CommitCounter commits,
    ActivitySource activity,
    DiscordAuth auth,
    TokenStore store,
    IPresenceDisplay display,
    TimeProvider time,
    ILogger<PresenceLoop> logger,
    GitHubDiscordPresence.Telemetry.PresenceStatus? status = null)
{
    /// <summary>Renew the access token when it has less than this left (it lasts 7 days).</summary>
    public static readonly TimeSpan RefreshAhead = TimeSpan.FromDays(1);

    public static readonly TimeSpan RetryAfterError = TimeSpan.FromMinutes(2);

    private TokenSet? _tokens;
    private string? _login;
    private TokenSetup? _setup;
    private PresenceComposer? _composer;
    private ActivitySummary? _summary;
    private CiState? _ci;
    private string? _ciSha;
    private DateTimeOffset _nextLogin = DateTimeOffset.MinValue;
    private DateTimeOffset _nextPoll = DateTimeOffset.MinValue;
    private DateTimeOffset _nextRefresh = DateTimeOffset.MinValue;
    private int _turn;

    /// <summary>
    /// The kept tokens, or a new device sign-in when there are none (this waits for the user). Hands the token to the
    /// display, which connects.
    /// </summary>
    public async Task SignInAsync(CancellationToken ct)
    {
        _tokens = store.Load();
        if (_tokens is null)
        {
            _tokens = await auth.SignInAsync(ct);
            store.Save(_tokens);
        }
        display.SetToken(_tokens.AccessToken);
    }

    public async Task TurnAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await RenewIfDueAsync(now, ct);
        if (_login is null)
            await ReadLoginAsync(now, ct);
        if (_login is not null && now >= _nextPoll)
            await PollAsync(now, ct);

        // Composed every turn from the last summary: the cards rotate between polls.
        IReadOnlyList<PresenceCard> cards = _summary is null || _composer is null ? [] : _composer.Compose(_summary, time.GetUtcNow(), _ci);
        display.Show(cards.Count == 0 ? null : cards[_turn++ % cards.Count]);
    }

    private async Task RenewIfDueAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (_tokens is null || _tokens.ExpiresAt - now >= RefreshAhead || now < _nextRefresh)
            return;
        try
        {
            TokenSet renewed;
            try
            {
                renewed = await auth.RefreshAsync(_tokens.RefreshToken, ct);
                logger.LogInformation("Renewed the Discord access token");
            }
            catch (SignInRequiredException e)
            {
                logger.LogWarning("{Reason}; signing in again", e.Message);
                store.Delete();
                renewed = await auth.SignInAsync(ct);
            }
            store.Save(renewed);
            _tokens = renewed;
            display.SetToken(renewed.AccessToken);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "Renewing the Discord token failed; trying again in {Delay}", RetryAfterError);
            _nextRefresh = now + RetryAfterError;
        }
    }

    private async Task ReadLoginAsync(DateTimeOffset now, CancellationToken ct)
    {
        if (now < _nextLogin)
            return;
        try
        {
            var (login, scopes) = await github.GetUserAsync(ct);
            _setup = TokenSetup.Evaluate(githubToken, scopes);
            foreach (var warning in _setup.Warnings)
                logger.LogWarning("{Warning}", warning);
            _login = login;
            _composer = new PresenceComposer(login, options.PrivateImageUrl);
            logger.LogInformation("Showing GitHub activity of {Login} ({Kind} token)", login, _setup.Kind);
        }
        // A rejected token is a setup error, not an outage: it stops the service with the reason.
        catch (Exception e) when (e is not TokenRejectedException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "Reading the GitHub user failed; trying again in {Delay}", RetryAfterError);
            _nextLogin = now + RetryAfterError;
        }
    }

    /// <summary>
    /// The CI result of the latest push's commit (public repositories only: a private one's commit isn't kept). A
    /// finished result for the same commit isn't asked again; if it can't be read this time, the last one stays.
    /// </summary>
    private async Task ReadCiAsync(CancellationToken ct)
    {
        if (_summary?.LatestPush is not { Head: { } sha, Repo.FullName: { } repo })
        {
            (_ci, _ciSha) = (null, null);
            return;
        }
        if (sha == _ciSha && _ci is CiState.Passed or CiState.Failed)
            return;
        try
        {
            _ci = await github.GetCommitCiAsync(repo, sha, ct);
            _ciSha = sha;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // Another commit's result would be wrong for this one.
            if (sha != _ciSha)
                _ci = null;
            logger.LogWarning(e, "Reading the latest commit's CI failed; keeping the last result for the same commit");
        }
    }

    private async Task PollAsync(DateTimeOffset now, CancellationToken ct)
    {
        // Each poll is a trace; its GitHub calls are HTTP client spans under it.
        using var trace = GitHubDiscordPresence.Telemetry.PresenceStatus.Source.StartActivity("Poll GitHub");
        try
        {
            var since = now - ActivitySummarizer.Window;
            var events = await activity.GetAsync(_login!, since, _setup!.Kind, ct);
            var pushes = events.Where(e => e.Push is not null && e.CreatedAt > since);
            var counted = await commits.CountAsync(pushes, _login!, ct);
            _summary = ActivitySummarizer.Summarize(events, counted, now);
            _nextPoll = now + options.MinimumPoll;
            status?.PollSucceeded(_summary);
            await ReadCiAsync(ct);
            trace?.SetTag("presence.pushes", _summary.Pushes);
            trace?.SetTag("presence.commits", _summary.Commits);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            status?.PollFailed();
            trace?.SetStatus(System.Diagnostics.ActivityStatusCode.Error, e.Message);
            logger.LogWarning(e, "Polling GitHub failed; keeping the last presence, trying again in {Delay}", RetryAfterError);
            _nextPoll = now + RetryAfterError;
        }
    }
}
