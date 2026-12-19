using GitHubDiscordPresence.Activity;
using GitHubDiscordPresence.Discord;
using GitHubDiscordPresence.GitHub;
using GitHubDiscordPresence.Presence;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace GitHubDiscordPresence;

public sealed class PresenceOptions
{
    /// <summary>The Discord application (its name is the "Playing ..." line). Required.</summary>
    public ulong ApplicationId { get; set; }

    /// <summary>Where the Discord tokens are kept between restarts.</summary>
    public string DataDirectory { get; set; } = "/data";

    /// <summary>How long each card shows before the next.</summary>
    public TimeSpan Rotation { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>The least time between GitHub polls; GitHub's X-Poll-Interval wins when it is longer.</summary>
    public TimeSpan MinimumPoll { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The image shown for a private repository instead of its owner's avatar.</summary>
    public string PrivateImageUrl { get; set; } = "https://github.githubassets.com/images/modules/logos_page/GitHub-Mark.png";
}

/// <summary>
/// Keeps the presence current: signs in to Discord (once; the tokens are then kept and renewed), polls GitHub, and
/// rotates the summary's cards. Nothing to show (a quiet day) clears the presence.
/// </summary>
public sealed class Worker(
    IOptions<PresenceOptions> options,
    GitHubClient github,
    CommitCounter commits,
    DiscordAuth auth,
    DiscordSession session,
    TimeProvider time,
    ILogger<Worker> logger) : BackgroundService
{
    /// <summary>Renew the access token when it has less than this left (it lasts 7 days).</summary>
    private static readonly TimeSpan RefreshAhead = TimeSpan.FromDays(1);

    private static readonly TimeSpan RetryAfterError = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        var o = options.Value;
        var store = new TokenStore(o.DataDirectory);
        var login = await github.GetLoginAsync(ct);
        logger.LogInformation("Showing GitHub activity of {Login}", login);
        var composer = new PresenceComposer(login, o.PrivateImageUrl);

        session.Start();
        var tokens = await EnsureTokensAsync(store, ct);
        session.SetToken(tokens.AccessToken);

        ActivitySummary? summary = null;
        var nextPoll = DateTimeOffset.MinValue;
        var turn = 0;
        while (!ct.IsCancellationRequested)
        {
            var now = time.GetUtcNow();
            try
            {
                if (tokens.ExpiresAt - now < RefreshAhead)
                {
                    tokens = await RenewAsync(store, tokens, ct);
                    session.SetToken(tokens.AccessToken);
                }
                if (now >= nextPoll)
                {
                    var page = await github.GetEventsAsync(login, now - ActivitySummarizer.Window, ct);
                    var pushes = page.Events.Where(e => e.Push is not null && e.CreatedAt > now - ActivitySummarizer.Window);
                    var counted = await commits.CountAsync(pushes, login, ct);
                    summary = ActivitySummarizer.Summarize(page.Events, counted, now);
                    var wait = page.PollInterval is { } p && p > o.MinimumPoll ? p : o.MinimumPoll;
                    nextPoll = now + wait;
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(e, "Updating from GitHub or Discord failed; keeping the last presence and retrying");
                nextPoll = now + RetryAfterError;
            }

            // Composed every turn, so "5m ago" keeps up between polls.
            IReadOnlyList<PresenceCard> cards = summary is null ? [] : composer.Compose(summary, time.GetUtcNow());
            session.Show(cards.Count == 0 ? null : cards[turn++ % cards.Count]);
            await Task.Delay(o.Rotation, time, ct);
        }
    }

    private async Task<TokenSet> EnsureTokensAsync(TokenStore store, CancellationToken ct)
    {
        var tokens = store.Load();
        if (tokens is null)
        {
            tokens = await auth.SignInAsync(ct);
            store.Save(tokens);
        }
        else if (tokens.ExpiresAt - time.GetUtcNow() < RefreshAhead)
        {
            tokens = await RenewAsync(store, tokens, ct);
        }
        return tokens;
    }

    private async Task<TokenSet> RenewAsync(TokenStore store, TokenSet tokens, CancellationToken ct)
    {
        TokenSet renewed;
        try
        {
            renewed = await auth.RefreshAsync(tokens.RefreshToken, ct);
            logger.LogInformation("Renewed the Discord access token");
        }
        catch (SignInRequiredException e)
        {
            logger.LogWarning("{Reason}; signing in again", e.Message);
            store.Delete();
            renewed = await auth.SignInAsync(ct);
        }
        store.Save(renewed);
        return renewed;
    }
}
