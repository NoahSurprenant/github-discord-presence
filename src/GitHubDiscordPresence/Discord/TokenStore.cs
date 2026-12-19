using System.Text.Json;

namespace GitHubDiscordPresence.Discord;

/// <summary>
/// Keeps the Discord tokens in one file on the data volume, so a restart doesn't need a new sign-in. Written to a
/// temporary file and renamed over the old one, so a crash mid-write never leaves a half file; readable by this user
/// only.
/// </summary>
public sealed class TokenStore(string directory)
{
    private string Path => System.IO.Path.Combine(directory, "discord-tokens.json");

    public TokenSet? Load()
    {
        if (!File.Exists(Path))
            return null;
        try
        {
            return JsonSerializer.Deserialize<TokenSet>(File.ReadAllText(Path));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Save(TokenSet tokens)
    {
        Directory.CreateDirectory(directory);
        var temp = Path + ".tmp";
        File.WriteAllText(temp, "");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.WriteAllText(temp, JsonSerializer.Serialize(tokens));
        File.Move(temp, Path, overwrite: true);
    }

    public void Delete()
    {
        if (File.Exists(Path))
            File.Delete(Path);
    }
}
