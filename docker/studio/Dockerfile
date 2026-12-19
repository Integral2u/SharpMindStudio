# syntax=docker/dockerfile:1.7
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# The SharpMind packages come from NuGet. The preview package feed is not
# copied here: publish the 1.1.4 packages before building the public image.
COPY Directory.Build.props Directory.Packages.props SharpMind.References.props ./
COPY SharpMind.Studio.Core/ SharpMind.Studio.Core/
COPY SharpMind.Studio/ SharpMind.Studio/

RUN dotnet restore SharpMind.Studio/SharpMind.Studio.csproj
RUN dotnet publish SharpMind.Studio/SharpMind.Studio.csproj \
    -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ARG SHARPMIND_VERSION=1.1.4
ARG SHARPMIND_REVISION=2e4984a
LABEL org.opencontainers.image.title="SharpMind Studio" \
      org.opencontainers.image.description="SharpMind Studio web app." \
      org.opencontainers.image.version="${SHARPMIND_VERSION}" \
      org.opencontainers.image.revision="${SHARPMIND_REVISION}" \
      org.opencontainers.image.source="https://github.com/Integral2u/SharpMindStudio" \
      org.opencontainers.image.vendor="Integral2u" \
      org.opencontainers.image.licenses="MIT"

COPY --from=build /app/publish .
COPY docker/entrypoint-drop.sh /app/entrypoint.sh
# Start as root only long enough to fix mounted-folder ownership, then drop to
# the unprivileged sharpmind user (UID 10001).
RUN sed -i 's/\r$//' /app/entrypoint.sh \
    && chmod +x /app/entrypoint.sh \
    && groupadd --gid 10001 sharpmind \
    && useradd --uid 10001 --gid 10001 --create-home --shell /usr/sbin/nologin sharpmind \
    && (getent group video >/dev/null && usermod -aG video sharpmind || true) \
    && mkdir -p /app/plugins /data/SharpMind \
    && chown -R sharpmind:sharpmind /app /data/SharpMind

ENV ASPNETCORE_ENVIRONMENT=Production \
    Studio__Root=/data/SharpMind \
    Studio__Url=http://0.0.0.0:5117 \
    Studio__LanUrl=http://0.0.0.0:5118 \
    Studio__LanEnabled=true \
    SHARPMIND_DATA=/data/SharpMind \
    SHARPMIND_PLUGINS=/app/plugins

EXPOSE 5117 5118
VOLUME ["/data/SharpMind"]

ENTRYPOINT ["/app/entrypoint.sh", "dotnet", "SharpMind.Studio.dll"]
