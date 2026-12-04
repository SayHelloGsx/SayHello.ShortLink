# syntax=docker/dockerfile:1.7

FROM node:24.23.0-bookworm-slim@sha256:f3690d9da7fcdea20facb2f14f08cbd0f6e442164d8b4bae44f11e850597b48f AS node

FROM mcr.microsoft.com/dotnet/sdk:10.0.404-noble@sha256:8c6edfb26c85153f236d26efebd9ad349aec403583f343f201ee67838b23658d AS build

ARG CONFIGURATION=Release
ARG NPM_REGISTRY=https://packagefeedproxy.microsoft.io/npm/
WORKDIR /src

COPY --from=node /usr/local/ /usr/local/
COPY --from=node /opt/yarn-v1.22.22/ /opt/yarn-v1.22.22/

RUN npm config set registry "${NPM_REGISTRY}" \
    && yarn --version \
    && yarn config set registry "${NPM_REGISTRY}"

COPY . .

# Yarn's registry setting does not override absolute download URLs in yarn.lock.
RUN sed -i "s|https://registry\.npmjs\.org/|${NPM_REGISTRY%/}/|g" \
        host/src/SayHello.ShortLink.WebHost.Web/yarn.lock \
    && dotnet tool install \
        --tool-path /tools \
        Volo.Abp.Cli \
        --version 10.6.0 \
        --add-source https://packagefeedproxy.microsoft.io/nuget/v3/index.json \
        --ignore-failed-sources \
    && dotnet restore SayHello.ShortLink.slnx \
        --source https://packagefeedproxy.microsoft.io/nuget/v3/index.json \
    && /tools/abp install-libs \
        --working-directory /src/host/src/SayHello.ShortLink.WebHost.Web \
    && dotnet publish \
        host/src/SayHello.ShortLink.WebHost.Web/SayHello.ShortLink.WebHost.Web.csproj \
        --configuration ${CONFIGURATION} \
        --no-restore \
        --output /out/web \
        /p:UseAppHost=false \
    && dotnet publish \
        host/src/SayHello.ShortLink.WebHost.DbMigrator/SayHello.ShortLink.WebHost.DbMigrator.csproj \
        --configuration ${CONFIGURATION} \
        --no-restore \
        --output /out/migrator \
        /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble@sha256:aac50ceef10391e78a899e3d2ccd00bbafa2dcb56ccf4586cbccf00edb84fc21 AS web

WORKDIR /app
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build --chown=app:app /out/web .
COPY --from=build --chown=app:app /out/migrator ./migrator

USER app
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "SayHello.ShortLink.WebHost.Web.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble@sha256:aac50ceef10391e78a899e3d2ccd00bbafa2dcb56ccf4586cbccf00edb84fc21 AS migrator

WORKDIR /app
COPY --from=build --chown=app:app /out/migrator .

USER app
ENTRYPOINT ["dotnet", "SayHello.ShortLink.WebHost.DbMigrator.dll"]
