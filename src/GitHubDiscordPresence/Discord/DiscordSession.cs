using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using GitHubDiscordPresence.Presence;
using Microsoft.Extensions.Logging;

namespace GitHubDiscordPresence.Discord;

/// <summary>
/// A Social SDK client signed in as the user, connected straight to Discord (no Discord app needed anywhere), which
/// shows one presence card at a time. The SDK isn't thread-safe and runs its callbacks from
/// <c>Discord_RunCallbacks</c>, so everything that touches it happens on this class's own thread; the public methods
/// only queue work for it.
/// </summary>
public sealed unsafe class DiscordSession : IPresenceDisplay, IDisposable
{
    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(30);

    private readonly ulong _applicationId;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;
    private readonly ConcurrentQueue<Action> _work = new();
    private readonly Thread _thread;
    private readonly CancellationTokenSource _stop = new();
    private GCHandle _self;
    private DiscordHandle* _client;

    // Owned by the SDK thread.
    private bool _hasToken;
    private bool _connectRequested;
    private DateTimeOffset? _reconnectAt;
    private PresenceCard? _desired;
    private PresenceCard? _shown;
    private bool _cleared = true;

    private volatile ClientStatus _status = ClientStatus.Disconnected;

    private readonly GitHubDiscordPresence.Telemetry.PresenceStatus? _presenceStatus;

    public DiscordSession(ulong applicationId, ILogger<DiscordSession> logger, TimeProvider time,
        GitHubDiscordPresence.Telemetry.PresenceStatus? presenceStatus = null)
    {
        _presenceStatus = presenceStatus;
        _applicationId = applicationId;
        _logger = logger;
        _time = time;
        _thread = new Thread(Run) { Name = "discord-sdk", IsBackground = true };
    }

    public bool IsReady => _status == ClientStatus.Ready;

    public void Start() => _thread.Start();

    /// <summary>Signs the client in with a (new) access token, connecting it the first time.</summary>
    public void SetToken(string accessToken) => _work.Enqueue(() => ApplyToken(accessToken));

    /// <summary>The card to show, or null to clear the presence. Shown once the client is ready.</summary>
    public void Show(PresenceCard? card) => _work.Enqueue(() =>
    {
        _desired = card;
        ApplyPresence();
    });

    private void Run()
    {
        _client = (DiscordHandle*)NativeMemory.AllocZeroed((nuint)sizeof(DiscordHandle));
        Native.Discord_Client_Init(_client);
        Native.Discord_Client_SetApplicationId(_client, _applicationId);
        _self = GCHandle.Alloc(this);
        // The SDK first looks for a Discord app on this machine to borrow its sign-in, finds none, and logs an RPC
        // error every few seconds about it; nothing below Error is worth keeping.
        Native.Discord_Client_AddLogCallback(_client, &OnLog, &NoFree, GCHandle.ToIntPtr(_self), (int)LoggingSeverity.Error);
        Native.Discord_Client_SetStatusChangedCallback(_client, &OnStatusChanged, &NoFree, GCHandle.ToIntPtr(_self));

        while (!_stop.IsCancellationRequested)
        {
            while (_work.TryDequeue(out var action))
                action();
            if (_reconnectAt is { } at && _time.GetUtcNow() >= at)
            {
                _reconnectAt = null;
                _logger.LogInformation("Reconnecting to Discord");
                Native.Discord_Client_Connect(_client);
            }
            Native.Discord_RunCallbacks();
            Thread.Sleep(50);
        }

        // Leave nothing behind on the profile.
        if (_status == ClientStatus.Ready)
        {
            Native.Discord_Client_ClearRichPresence(_client);
            for (var i = 0; i < 20; i++)
            {
                Native.Discord_RunCallbacks();
                Thread.Sleep(50);
            }
        }
        Native.Discord_Client_Disconnect(_client);
        Native.Discord_Client_Drop(_client);
        NativeMemory.Free(_client);
        _self.Free();
    }

    private void ApplyToken(string accessToken)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(accessToken);
        var state = GCHandle.Alloc(this);
        fixed (byte* p = bytes)
        {
            var token = new DiscordString { Ptr = p, Size = (nuint)bytes.Length };
            Native.Discord_Client_UpdateToken(_client, Native.TokenTypeBearer, token, &OnTokenUpdated, &FreeHandle, GCHandle.ToIntPtr(state));
        }
    }

    private void TokenUpdated(bool ok, string text)
    {
        if (!ok)
        {
            _logger.LogError("Discord refused the access token: {Result}", text);
            return;
        }
        _hasToken = true;
        if (!_connectRequested)
        {
            _connectRequested = true;
            _logger.LogInformation("Connecting to Discord");
            Native.Discord_Client_Connect(_client);
        }
    }

    private void StatusChanged(ClientStatus status, int error, int detail)
    {
        _status = status;
        _presenceStatus?.DiscordStatusChanged(status.ToString(), status == ClientStatus.Ready);
        if (error != 0)
            _logger.LogWarning("Discord client {Status}, error {Error} ({Detail})", status, error, detail);
        else
            _logger.LogInformation("Discord client {Status}", status);

        if (status == ClientStatus.Ready)
        {
            // A fresh connection shows nothing until told again.
            _shown = null;
            _cleared = true;
            ApplyPresence();
        }
        else if (status == ClientStatus.Disconnected && _hasToken && !_stop.IsCancellationRequested)
        {
            _reconnectAt = _time.GetUtcNow() + ReconnectDelay;
        }
    }

    private void ApplyPresence()
    {
        if (_status != ClientStatus.Ready)
            return;
        if (_desired is null)
        {
            if (!_cleared)
            {
                Native.Discord_Client_ClearRichPresence(_client);
                _cleared = true;
                _shown = null;
            }
            return;
        }
        if (_desired == _shown)
            return;

        var card = _desired;
        var activity = new DiscordHandle();
        Native.Discord_Activity_Init(&activity);
        BuildActivity(&activity, card);

        var callbackState = GCHandle.Alloc(this);
        Native.Discord_Client_UpdateRichPresence(_client, &activity, &OnPresenceUpdated, &FreeHandle, GCHandle.ToIntPtr(callbackState));
        Native.Discord_Activity_Drop(&activity);
        _shown = card;
        _cleared = false;
    }

    /// <summary>Fills an initialised activity with everything a card says: every SDK setter the presence uses.</summary>
    private static void BuildActivity(DiscordHandle* activity, PresenceCard card)
    {
        var assets = new DiscordHandle();
        Native.Discord_Activity_SetType(activity, Native.ActivityTypePlaying);
        Native.WithString(activity, card.Details, &Native.Discord_Activity_SetDetails);
        Native.WithString(activity, card.State, &Native.Discord_Activity_SetState);
        if (card.DetailsUrl is not null)
            Native.WithString(activity, card.DetailsUrl, &Native.Discord_Activity_SetDetailsUrl);
        if (card.StateUrl is not null)
            Native.WithString(activity, card.StateUrl, &Native.Discord_Activity_SetStateUrl);
        // The member list shows the top line ("64 commits · 6 repos · last 24h"), not "Playing <app>".
        var display = Native.StatusDisplayDetails;
        Native.Discord_Activity_SetStatusDisplayType(activity, &display);

        Native.Discord_ActivityAssets_Init(&assets);
        if (card.LargeImageUrl is not null)
            Native.WithString(&assets, card.LargeImageUrl, &Native.Discord_ActivityAssets_SetLargeImage);
        if (card.LargeText is not null)
            Native.WithString(&assets, card.LargeText, &Native.Discord_ActivityAssets_SetLargeText);
        if (card.SmallImageUrl is not null)
            Native.WithString(&assets, card.SmallImageUrl, &Native.Discord_ActivityAssets_SetSmallImage);
        if (card.SmallText is not null)
            Native.WithString(&assets, card.SmallText, &Native.Discord_ActivityAssets_SetSmallText);
        Native.Discord_Activity_SetAssets(activity, &assets);

        if (card.Since is { } since)
        {
            // Discord's timer counts from here (milliseconds since the Unix epoch), not from this update.
            var timestamps = new DiscordHandle();
            Native.Discord_ActivityTimestamps_Init(&timestamps);
            Native.Discord_ActivityTimestamps_SetStart(&timestamps, (ulong)since.ToUnixTimeMilliseconds());
            Native.Discord_Activity_SetTimestamps(activity, &timestamps);
            Native.Discord_ActivityTimestamps_Drop(&timestamps);
        }
        Native.Discord_ActivityAssets_Drop(&assets);

        foreach (var b in card.Buttons.Take(2))
        {
            var button = new DiscordHandle();
            Native.Discord_ActivityButton_Init(&button);
            Native.WithString(&button, b.Label, &Native.Discord_ActivityButton_SetLabel);
            Native.WithString(&button, b.Url, &Native.Discord_ActivityButton_SetUrl);
            Native.Discord_Activity_AddButton(activity, &button);
            Native.Discord_ActivityButton_Drop(&button);
        }
    }

    private void PresenceUpdated(bool ok, string text)
    {
        if (ok)
            return;
        _logger.LogWarning("Discord refused the presence: {Result}", text);
        _shown = null; // try again with the next card
    }

    private static DiscordSession From(nint userData) => (DiscordSession)GCHandle.FromIntPtr(userData).Target!;

    [UnmanagedCallersOnly]
    private static void OnLog(DiscordString message, int severity, nint userData)
    {
        var text = message.Read().TrimEnd();
        Native.Discord_Free(message.Ptr);
        From(userData)._logger.LogWarning("Discord SDK: {Message}", text);
    }

    [UnmanagedCallersOnly]
    private static void OnStatusChanged(int status, int error, int detail, nint userData) =>
        From(userData).StatusChanged((ClientStatus)status, error, detail);

    [UnmanagedCallersOnly]
    private static void OnTokenUpdated(DiscordHandle* result, nint userData)
    {
        var (ok, text) = Native.TakeResult(result);
        From(userData).TokenUpdated(ok, text);
    }

    [UnmanagedCallersOnly]
    private static void OnPresenceUpdated(DiscordHandle* result, nint userData)
    {
        var (ok, text) = Native.TakeResult(result);
        From(userData).PresenceUpdated(ok, text);
    }

    /// <summary>Frees a per-call callback's handle once the SDK is done with the callback.</summary>
    [UnmanagedCallersOnly]
    private static void FreeHandle(nint userData) => GCHandle.FromIntPtr(userData).Free();

    /// <summary>For the long-lived callbacks: their handle is the session's own, freed when the thread ends.</summary>
    [UnmanagedCallersOnly]
    private static void NoFree(nint userData)
    {
    }

    /// <summary>
    /// Loads the SDK, makes and drops a client without connecting, and builds a card with every field set, so each
    /// SDK function the presence calls is found in the library: the image's smoke test.
    /// </summary>
    public static void SelfTest(ulong applicationId)
    {
        var client = new DiscordHandle();
        Native.Discord_Client_Init(&client);
        Native.Discord_Client_SetApplicationId(&client, applicationId);
        Native.Discord_RunCallbacks();
        Native.Discord_Client_Drop(&client);

        var card = new PresenceCard("details", "state", "https://example.com/large.png", "large", [new PresenceButton("label", "https://example.com")], DateTimeOffset.UnixEpoch)
        {
            DetailsUrl = "https://example.com/details",
            StateUrl = "https://example.com/state",
            SmallImageUrl = "https://example.com/small.png",
            SmallText = "small",
        };
        var activity = new DiscordHandle();
        Native.Discord_Activity_Init(&activity);
        BuildActivity(&activity, card);
        Native.Discord_Activity_Drop(&activity);
    }

    public void Dispose()
    {
        _stop.Cancel();
        if (_thread.IsAlive)
            _thread.Join(TimeSpan.FromSeconds(5));
        _stop.Dispose();
    }
}
