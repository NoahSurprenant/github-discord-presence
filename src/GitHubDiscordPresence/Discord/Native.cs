using System.Runtime.InteropServices;
using System.Text;

namespace GitHubDiscordPresence.Discord;

// The few functions of the Discord Social SDK's C API (cdiscord.h) the presence uses. Every SDK object is a struct
// holding one opaque pointer, which the caller allocates and the SDK fills in (Init) and frees (Drop). Strings go in as
// (pointer, length) and the SDK copies them; strings the SDK hands out are freed with Discord_Free.

[StructLayout(LayoutKind.Sequential)]
internal struct DiscordHandle
{
    public nint Opaque;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DiscordString
{
    public byte* Ptr;
    public nuint Size;

    public readonly string Read() => Ptr == null ? "" : Encoding.UTF8.GetString(Ptr, checked((int)Size));
}

internal enum ClientStatus
{
    Disconnected = 0,
    Connecting = 1,
    Connected = 2,
    Ready = 3,
    Reconnecting = 4,
    Disconnecting = 5,
    HttpWait = 6,
}

internal enum LoggingSeverity
{
    Verbose = 1,
    Info = 2,
    Warning = 3,
    Error = 4,
    None = 5,
}

internal static unsafe class Native
{
    private const string Lib = "discord_partner_sdk";

    public const int ActivityTypePlaying = 0;
    public const int TokenTypeBearer = 1;

    /// <summary>StatusDisplayTypes.Details: the member list shows the top line instead of the app's name.</summary>
    public const int StatusDisplayDetails = 2;

    [DllImport(Lib)] public static extern void Discord_RunCallbacks();
    [DllImport(Lib)] public static extern void Discord_Free(void* ptr);

    [DllImport(Lib)] public static extern void Discord_Client_Init(DiscordHandle* self);
    [DllImport(Lib)] public static extern void Discord_Client_Drop(DiscordHandle* self);
    [DllImport(Lib)] public static extern void Discord_Client_SetApplicationId(DiscordHandle* self, ulong applicationId);
    [DllImport(Lib)] public static extern void Discord_Client_Connect(DiscordHandle* self);
    [DllImport(Lib)] public static extern void Discord_Client_Disconnect(DiscordHandle* self);
    [DllImport(Lib)] public static extern void Discord_Client_ClearRichPresence(DiscordHandle* self);

    [DllImport(Lib)]
    public static extern void Discord_Client_AddLogCallback(
        DiscordHandle* self,
        delegate* unmanaged<DiscordString, int, nint, void> callback,
        delegate* unmanaged<nint, void> userDataFree,
        nint userData,
        int minSeverity);

    [DllImport(Lib)]
    public static extern void Discord_Client_SetStatusChangedCallback(
        DiscordHandle* self,
        delegate* unmanaged<int, int, int, nint, void> callback,
        delegate* unmanaged<nint, void> userDataFree,
        nint userData);

    [DllImport(Lib)]
    public static extern void Discord_Client_UpdateToken(
        DiscordHandle* self,
        int tokenType,
        DiscordString token,
        delegate* unmanaged<DiscordHandle*, nint, void> callback,
        delegate* unmanaged<nint, void> userDataFree,
        nint userData);

    [DllImport(Lib)]
    public static extern void Discord_Client_UpdateRichPresence(
        DiscordHandle* self,
        DiscordHandle* activity,
        delegate* unmanaged<DiscordHandle*, nint, void> callback,
        delegate* unmanaged<nint, void> userDataFree,
        nint userData);

    [DllImport(Lib)] public static extern byte Discord_ClientResult_Successful(DiscordHandle* self);
    [DllImport(Lib)] public static extern void Discord_ClientResult_ToString(DiscordHandle* self, DiscordString* returnValue);
    [DllImport(Lib)] public static extern void Discord_ClientResult_Drop(DiscordHandle* self);

    [DllImport(Lib)] public static extern void Discord_Activity_Init(DiscordHandle* self);
    [DllImport(Lib)] public static extern void Discord_Activity_Drop(DiscordHandle* self);
    [DllImport(Lib)] public static extern void Discord_Activity_SetType(DiscordHandle* self, int value);
    [DllImport(Lib)] public static extern void Discord_Activity_SetDetails(DiscordHandle* self, DiscordString* value);
    [DllImport(Lib)] public static extern void Discord_Activity_SetState(DiscordHandle* self, DiscordString* value);
    [DllImport(Lib)] public static extern void Discord_Activity_SetAssets(DiscordHandle* self, DiscordHandle* value);
    [DllImport(Lib)] public static extern void Discord_Activity_SetDetailsUrl(DiscordHandle* self, DiscordString* value);
    [DllImport(Lib)] public static extern void Discord_Activity_SetStateUrl(DiscordHandle* self, DiscordString* value);
    [DllImport(Lib)] public static extern void Discord_Activity_SetStatusDisplayType(DiscordHandle* self, int* value);
    [DllImport(Lib)] public static extern void Discord_Activity_SetTimestamps(DiscordHandle* self, DiscordHandle* value);

    [DllImport(Lib)] public static extern void Discord_ActivityTimestamps_Init(DiscordHandle* self);
    [DllImport(Lib)] public static extern void Discord_ActivityTimestamps_Drop(DiscordHandle* self);
    [DllImport(Lib)] public static extern void Discord_ActivityTimestamps_SetStart(DiscordHandle* self, ulong value);
    [DllImport(Lib)] public static extern void Discord_Activity_AddButton(DiscordHandle* self, DiscordHandle* button);

    [DllImport(Lib)] public static extern void Discord_ActivityAssets_Init(DiscordHandle* self);
    [DllImport(Lib)] public static extern void Discord_ActivityAssets_Drop(DiscordHandle* self);
    [DllImport(Lib)] public static extern void Discord_ActivityAssets_SetLargeImage(DiscordHandle* self, DiscordString* value);
    [DllImport(Lib)] public static extern void Discord_ActivityAssets_SetLargeText(DiscordHandle* self, DiscordString* value);
    [DllImport(Lib)] public static extern void Discord_ActivityAssets_SetSmallImage(DiscordHandle* self, DiscordString* value);
    [DllImport(Lib)] public static extern void Discord_ActivityAssets_SetSmallText(DiscordHandle* self, DiscordString* value);

    [DllImport(Lib)] public static extern void Discord_ActivityButton_Init(DiscordHandle* self);
    [DllImport(Lib)] public static extern void Discord_ActivityButton_Drop(DiscordHandle* self);
    [DllImport(Lib)] public static extern void Discord_ActivityButton_SetLabel(DiscordHandle* self, DiscordString value);
    [DllImport(Lib)] public static extern void Discord_ActivityButton_SetUrl(DiscordHandle* self, DiscordString value);

    /// <summary>Calls an SDK setter that takes a string by pointer; the SDK copies it during the call.</summary>
    public static void WithString(DiscordHandle* self, string value, delegate*<DiscordHandle*, DiscordString*, void> setter)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        fixed (byte* p = bytes)
        {
            var s = new DiscordString { Ptr = p, Size = (nuint)bytes.Length };
            setter(self, &s);
        }
    }

    /// <summary>Calls an SDK setter that takes a string by value; the SDK copies it during the call.</summary>
    public static void WithString(DiscordHandle* self, string value, delegate*<DiscordHandle*, DiscordString, void> setter)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        fixed (byte* p = bytes)
            setter(self, new DiscordString { Ptr = p, Size = (nuint)bytes.Length });
    }

    /// <summary>A callback result's text, and drops the result (the callee owns it).</summary>
    public static (bool Ok, string Text) TakeResult(DiscordHandle* result)
    {
        var ok = Discord_ClientResult_Successful(result) != 0;
        DiscordString s;
        Discord_ClientResult_ToString(result, &s);
        var text = s.Read();
        Discord_Free(s.Ptr);
        Discord_ClientResult_Drop(result);
        return (ok, text);
    }
}
