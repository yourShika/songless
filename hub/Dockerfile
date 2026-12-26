# Songless Hub. Build from the hub/ directory:  docker build -t songless-hub .
# Multi-stage: the SDK image builds, the ASP.NET runtime image runs it as the non-root user "app" (UID 1654).

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1
WORKDIR /src
COPY Directory.Build.props ./
COPY src/ src/
RUN dotnet publish src/Songless.Hub.Server/Songless.Hub.Server.csproj -c Release -o /app --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:10.0
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    SONGLESS_HUB_DATA=/data \
    SONGLESS_HUB_PORT=7843
WORKDIR /app
COPY --from=build /app ./
# The data volume must belong to the app user; a named volume takes this ownership on first use. /backups is for a folder of
# the host (server/compose.yaml), which has to belong to the same user.
RUN mkdir -p /data /backups && chown "$APP_UID:$APP_UID" /data /backups && chmod 700 /data /backups
# The commands by a short name:  docker compose exec hub songless devices
RUN printf '#!/bin/sh\nexec dotnet /app/Songless.Hub.Server.dll "$@"\n' > /usr/local/bin/songless && chmod 755 /usr/local/bin/songless
USER $APP_UID
VOLUME /data
# 7847: the page for a party's guests (SONGLESS_HUB_PARTY=1).
# 7844: plain HTTP for a proxy beside this container (SONGLESS_HUB_INTERNET_URL). Never publish it.
EXPOSE 7843 7844 7847
ENTRYPOINT ["dotnet", "Songless.Hub.Server.dll"]
CMD ["run"]
