# The presence service. The Discord Social SDK's Linux library (libdiscord_partner_sdk.so) is not in this repository:
# it comes from Discord's Developer Portal, and the build expects it at native/ (CI fetches it from a private copy).
# The image therefore carries Discord's SDK and is published privately.
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG SOURCE_REVISION=
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY src ./src
RUN dotnet publish src/GitHubDiscordPresence/GitHubDiscordPresence.csproj -c Release -o /app /p:UseAppHost=false /p:SourceRevisionId=$SOURCE_REVISION

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
# The SDK links against libatomic, ALSA, PulseAudio and X11 (the last three for voice and its overlay, unused here) and
# won't load without them.
RUN apt-get update \
 && apt-get install -y --no-install-recommends libatomic1 libasound2t64 libpulse0 libx11-6 \
 && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
COPY native/libdiscord_partner_sdk.so ./
# The SDK keeps small files under HOME; /tmp is the writable place in a read-only container.
ENV HOME=/tmp
# The health endpoints (/health, /health/live, /health/ready); nothing else is served.
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
# The runtime image's own non-root user, by number so Kubernetes can check runAsNonRoot.
USER $APP_UID
ENTRYPOINT ["dotnet", "GitHubDiscordPresence.dll"]
