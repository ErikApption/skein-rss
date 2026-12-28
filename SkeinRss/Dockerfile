# Build context is the repository root:  docker build -f SkeinRss/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# global.json pins the SDK; Directory.* files provide central package management.
# Restore first, from the project file alone, so the restore layer is reused until a package changes.
COPY global.json Directory.Build.props Directory.Build.targets Directory.Packages.props ./
COPY SkeinRss/SkeinRss.csproj SkeinRss/
RUN dotnet restore SkeinRss/SkeinRss.csproj

COPY SkeinRss/ SkeinRss/
RUN dotnet publish SkeinRss/SkeinRss.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
COPY --from=build /app .

# One HTTP port: the web app and its WebSocket connection. Put a TLS proxy in front.
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ConnectionStrings__Default="Data Source=/data/rssfeed.db" \
    DataProtection__KeysPath=/data/keys \
    Tagging__ModelPath=/data/models/ag-news \
    Tagging__TopicModelPath=/data/models/deberta-nli \
    Tagging__PlaceModelPath=/data/models/ner

RUN mkdir -p /data && chown -R $APP_UID /data
USER $APP_UID
VOLUME /data
EXPOSE 8080

ENTRYPOINT ["dotnet", "SkeinRss.dll"]