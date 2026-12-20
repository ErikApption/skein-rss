# WASM host: publishes the Uno WebAssembly app and serves it from ASP.NET Core.
# Build context is the repository root:  docker build -f rss-smartfeed.Server/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# The Uno WebAssembly build links the runtime with Emscripten, which needs the wasm-tools workload and Python.
RUN apt-get update \
    && apt-get install -y --no-install-recommends python3 xz-utils \
    && rm -rf /var/lib/apt/lists/* \
    && dotnet workload install wasm-tools

COPY . .
RUN dotnet publish rss-smartfeed.Server/rss-smartfeed.Server.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
COPY --from=build /app .

# aspnet images listen on 8080 by default and run as a non-root user.
EXPOSE 8080
ENTRYPOINT ["dotnet", "RssSmartfeed.Server.dll"]
