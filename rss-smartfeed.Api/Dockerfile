# Build context is the repository root:  docker build -f rss-smartfeed.Api/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# global.json pins the SDK; Directory.* files provide central package management.
COPY global.json Directory.Build.props Directory.Build.targets Directory.Packages.props ./
COPY rss-smartfeed.Api/rss-smartfeed.Api.csproj rss-smartfeed.Api/
RUN dotnet restore rss-smartfeed.Api/rss-smartfeed.Api.csproj

COPY rss-smartfeed.Api/ rss-smartfeed.Api/
RUN dotnet publish rss-smartfeed.Api/rss-smartfeed.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
COPY --from=build /app .

# 8080: REST/JSON, Swagger, gRPC-Web (HTTP/1.1). 8081: native gRPC (HTTP/2 cleartext, put TLS in front).
ENV Kestrel__Endpoints__Web__Url=http://+:8080 \
    Kestrel__Endpoints__Web__Protocols=Http1 \
    Kestrel__Endpoints__Grpc__Url=http://+:8081 \
    Kestrel__Endpoints__Grpc__Protocols=Http2 \
    ConnectionStrings__Default="Data Source=/data/rssfeed.db" \
    DataProtection__KeysPath=/data/keys \
    Auth__KeysPath=/data/oidc-keys

RUN mkdir -p /data && chown -R $APP_UID /data
USER $APP_UID
VOLUME /data
EXPOSE 8080 8081
ENTRYPOINT ["dotnet", "RssSmartfeed.Api.dll"]
