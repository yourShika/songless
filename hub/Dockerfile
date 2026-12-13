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
# The data volume must belong to the app user; a named volume takes this ownership on first use.
RUN mkdir -p /data && chown "$APP_UID:$APP_UID" /data && chmod 700 /data
USER $APP_UID
VOLUME /data
# 7847: the page for a party's guests (SONGLESS_HUB_PARTY=1).
EXPOSE 7843 7847
ENTRYPOINT ["dotnet", "Songless.Hub.Server.dll"]
CMD ["run"]
