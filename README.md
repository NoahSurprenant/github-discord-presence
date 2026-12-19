# github-discord-presence

Shows your recent GitHub activity as your Discord Rich Presence, from a server: no Discord app has to be open
anywhere, so it shows while you're only on your phone.

```
Playing GitHub Presence
  12 commits · 3 repos · last 24h
  Pushed to Grif · 5m ago
```

The presence rotates every 20 seconds through:

- commits and repositories in the last 24 hours, and the latest push
- the most active repository (when you pushed to more than one)
- pull requests merged in the last 24 hours, and the latest one

**Private repositories are never named, linked or pictured.** They show as "a private repo", with a generic picture
and no repository button. A day with no pushes or merges clears the presence.

## How it works

- **GitHub:** your event timeline (`GET /users/{login}/events`, polled with its ETag at GitHub's requested interval).
  Push events no longer list their commits, so each push's commits are read once from the compare API, and only
  commits you authored count; a commit pushed twice counts once.
- **Discord:** the [Discord Social SDK](https://discord.com/developers/docs/discord-social-sdk/overview), which
  connects to Discord directly as you. You sign in once with OAuth2's device flow (as on a console: open
  discord.com/activate on your phone and enter the code from the log). The tokens are kept on a volume and renewed
  before they expire, so you don't sign in again.

## Setting it up

1. **Discord application.** In the [Developer Portal](https://discord.com/developers/applications), create an
   application. Its name is the "Playing ..." line. On **OAuth2**, turn on **Public Client** and add the redirect
   `http://127.0.0.1/callback`. Under **Games → Social SDK → Getting Started**, submit the form to enable the SDK.
2. **The SDK.** Discord's SDK is downloaded from the portal (**Social SDK → Downloads**, the C++ SDK) and isn't in
   this repository. The image build expects `native/libdiscord_partner_sdk.so` from the archive's
   `discord_social_sdk/lib/release/`. The resulting image carries Discord's SDK: keep it private.
3. **GitHub token.** A token that can read your events. A classic token with `repo` includes private repositories'
   events (shown only as "a private repo"); with no scopes it sees public activity only.
4. **Run it.** The Helm chart (`charts/github-discord-presence`) runs one pod with a small volume for the tokens:

   ```yaml
   applicationId: "<your application ID>"
   github:
     existingSecret: <a Secret with GITHUB_TOKEN>
   imagePullSecrets:
     - name: <a pull secret for your image>
   ```

5. **Sign in.** On first start the log says
   `Discord sign-in needed: open https://discord.com/activate?user_code=...`. Open it on any device and approve.
6. In Discord, **User Settings → Activity Privacy → Share your detected activities with others** must be on.

## Developing

`dotnet test GitHubDiscordPresence.slnx` runs the unit tests; they need no SDK. The SDK binding
(`src/GitHubDiscordPresence/Discord/Native.cs`) covers the few functions of the SDK's C API the service uses.

## License

MIT for this code. The Discord Social SDK is Discord's and is under Discord's terms.
