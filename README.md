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

## GitHub tokens

The service tells the two kinds apart by their prefix, checks the token when it starts, and logs what's missing. A
token GitHub rejects (wrong, expired, revoked) stops the service with the reason; a token that works but can't see
private activity only logs a warning, and the presence shows public activity.

### Classic token (recommended)

GitHub → Settings → Developer settings → Personal access tokens → **Tokens (classic)** → Generate new token (classic).

| Scope | Needed for |
| --- | --- |
| `repo` | Private repositories' activity, and counting their commits. Without it only public activity shows (and the log says so). |

Nothing else. `repo` also allows writing to your repositories, which the service never does; GitHub has no
read-only version of it. With it, your activity timeline includes private events, and that one timeline is all the
service polls.

### Fine-grained token

GitHub → Settings → Developer settings → Personal access tokens → **Fine-grained tokens** → Generate new token.

| Setting | Value | Needed for |
| --- | --- | --- |
| Resource owner | your account | |
| Repository access | All repositories | Seeing your private repositories at all (the log warns if it sees none) |
| Repository permissions → Metadata | Read-only (added automatically) | Listing private repositories and reading their activity |
| Repository permissions → Contents | Read-only | Counting the commits in private pushes (without it, private pushes show but count no commits; the log warns) |

It is read-only, but GitHub never puts private events in a fine-grained token's timeline, whatever its permissions
(the timeline endpoint takes no permission for these tokens; "Events" under account permissions doesn't change it).
So the service reads public activity from the timeline and, for each of your own private repositories, its
[activity](https://docs.github.com/en/rest/repos/repos#list-repository-activities): the repository list hourly and
the activity every 5 minutes. Limits: only repositories your account owns (a fine-grained token has one owner, so
private organization repositories don't show), and merges appear without a number (private ones never show one
anyway).

## How it works

- **GitHub:** your event timeline (`GET /users/{login}/events`, polled with its ETag at GitHub's requested interval),
  plus each private repository's activity with a fine-grained token (above).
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
   `discord_social_sdk/lib/release/`. The resulting image carries Discord's SDK: **keep the image private.** Discord's
   [Developer Terms of Service](https://support-dev.discord.com/hc/en-us/articles/8562894815383-Discord-Developer-Terms-of-Service)
   count SDKs as "APIs", license them only "to integrate with, develop, and operate your Application" (2(a)), and
   forbid copying or redistributing them (2(b)); a public image would hand the SDK to anyone. GitHub gives a new
   package its repository's visibility, so a package created from a public repository starts public: make it private
   in the package's settings before the first publish (this repository's workflow refuses to push to a public one).
   The same terms (2(d)) keep your application's ID and other credentials out of public repositories: pass them as
   values or secrets.
3. **GitHub token.** Either kind works; see [GitHub tokens](#github-tokens) above.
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
