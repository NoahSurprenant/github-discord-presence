# github-discord-presence

Shows your recent GitHub activity as your Discord Rich Presence, from a server: no Discord app has to be open
anywhere, so it shows while you're only on your phone.

```
Playing GitHub Presence
  12 commits · 3 repos · last 24h
  Pushed to Grif
  05:12 elapsed
```

The presence rotates every 20 seconds through:

- commits and repositories in the last 24 hours, and the latest push
- the most active repository (when you pushed to more than one)
- pull requests merged in the last 24 hours, and the latest one

Discord's timer counts from your latest push or merge, the same on every card, so it keeps counting while they rotate.
The top line links to your GitHub profile and the bottom one to what it names (public only): the newest commit of the
latest push, the most active repository, or the merged pull request. On public cards the first button opens the same thing. The server member list shows the top line instead of "Playing <app>".

The small icon in the picture's corner is a language logo (public repositories only): on the commits and merges cards
the language of that commit or pull request, by the lines its files changed (Markdown, YAML and the like don't count),
else the repository's main language, which the most active card always shows. The logos are in `assets/icons`.

**Links on Discord's phone app are one line off.** The app sets Discord's documented fields: `details_url` on the
top line, `state_url` on the bottom. Discord's desktop app and website follow them. The phone app (seen on iPhone,
December 2026) moves each link up a line: the app name opens the profile, the top line opens what the bottom line
names, and the bottom line opens nothing. Nothing in the app can correct it, since there is no field for the name line.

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
| `repo` | Private repositories (yours and your organizations'), their activity and commits. Without it only public activity shows (and the log says so). |

Nothing else. `repo` also allows writing to your repositories, which the service never does; GitHub has no
read-only version of it. It sees every repository you can push to, organizations' included.

### Fine-grained token

GitHub → Settings → Developer settings → Personal access tokens → **Fine-grained tokens** → Generate new token.

| Setting | Value | Needed for |
| --- | --- | --- |
| Resource owner | your account | |
| Repository access | All repositories | Seeing your private repositories at all |
| Repository permissions → Metadata | Read-only (added automatically) | Listing repositories and their visibility |
| Repository permissions → Contents | Read-only | Reading private repositories' activity (pushes) and commits: without it private pushes don't show at all (the log warns) |

Nothing else: search (merged pull requests) takes no permission and returns what the token can see. "Events"
under account permissions isn't used.

It is read-only, but it has one owner: it sees your own repositories (forks included), and organizations' and other
people's only where they are public. Merged pull requests are found everywhere either way.

## How it works

- **GitHub, pushes:** every minute, the repositories you can push to (your own, forks included, ones you collaborate
  on, your organizations') sorted by last push, one call; for each with a new push in the last day, its
  [activity](https://docs.github.com/en/rest/repos/repos#list-repository-activities), which GitHub updates as soon as
  you push. Each push's commits are read once from the compare API: only commits you authored count, a commit pushed
  twice counts once, and a push with none of yours (a bot's, such as ArgoCD Image Updater pushing under your account)
  isn't shown.
- **GitHub, merges:** your pull requests merged in the last day, by search, in any repository on GitHub, other
  people's projects included.
- **Not the event timeline** (`GET /users/{login}/events`): GitHub adds push events to it hours late (we measured
  36-43 hours in December 2026; the docs say up to 6), so it can't tell what you did today.
- **Discord:** the [Discord Social SDK](https://discord.com/developers/docs/discord-social-sdk/overview), which
  connects to Discord directly as you. You sign in once with OAuth2's device flow (as on a console: open
  discord.com/activate on your phone and enter the code from the log). The tokens are kept on a volume and renewed
  before they expire, so you don't sign in again.

## Telemetry

Logs, metrics and traces go out over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set (the chart's `telemetry.endpoint`),
with `OTEL_SERVICE_NAME`, `OTEL_RESOURCE_ATTRIBUTES` (`deployment.environment.name`) and `OTEL_EXPORTER_OTLP_PROTOCOL`
(`grpc` or `http/protobuf`). Without an endpoint nothing is exported; logs always go to stdout as compact JSON.

- **Logs:** Serilog, to the console and the OTLP sink, with each line's trace and span id.
- **Traces:** each GitHub poll is a trace (`Poll GitHub`), its GitHub calls HTTP client spans under it.
- **Metrics:** runtime, process, HTTP client and server, health checks, and the app's own (`GitHubDiscordPresence`
  meter): `presence.discord.ready`, `presence.discord.sign_in_waiting`, `presence.github.polls` (by result),
  `presence.github.last_poll_age`, and the last day's `commits`, `pushes`, `repos` and `merged_pull_requests`.
- **Health:** port 8080. `/health/live` answers while the process runs; `/health/ready` fails while a Discord sign-in
  waits for approval (so an alert on the pod not being ready tells you to approve it); `/health` also reports
  Degraded when the Discord client isn't connected, GitHub hasn't been polled successfully for 10 minutes, or managed
  memory passes `HealthChecks__MaxAllocatedMegabytes`. Responses are the status word only.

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
