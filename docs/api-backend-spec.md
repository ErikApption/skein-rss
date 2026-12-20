# RSS SmartFeed backend API

Project: `rss-smartfeed.Api` (`RssSmartfeed.Api`, net11.0, ASP.NET Core). Tests: `rss-smartfeed.Api.Tests`.
The Uno WASM host (`rss-smartfeed.Server`) and its Weather sample are unchanged.

## Requirements

| Area | Decision |
|---|---|
| Authentication | The API is an OpenID Connect provider built on OpenIddict, with ASP.NET Core Identity users in SQLite. Clients use the authorization code flow with PKCE and refresh tokens. The API hosts the sign-in and registration pages. The access token goes in `Authorization: Bearer ...` on REST and gRPC calls. |
| Search | Feedly public search (`GET https://cloud.feedly.com/v3/search/feeds?query=&count=`) behind `IFeedSearchProvider`. The endpoint is undocumented, so calls have a 10 s timeout, a 10 min in-memory cache and a clear `Unavailable` error on failure. |
| Subscriptions | Stored per user. A category is assigned automatically from Feedly topics, with keyword rules as the fallback. A manual `SetCategory` overrides it. |
| Cache | Feed items are cached in SQLite and shared by all users. Refresh is lazy with a TTL (default 15 min), uses conditional GET (`ETag`, `If-Modified-Since`) and falls back to the stale cache when a feed fails. |
| Bulk call | `Feeds.GetUpdates(days)` returns all subscribed feeds in one response. `days` defaults to 1 (maximum 30). |
| Content | Summaries only. No article body and no content endpoint. Images are links to the original image; the server does not download or proxy them. |
| Composite tiles | Similar items from different feeds are grouped into stories (TF-IDF, see below). |
| Protocol | gRPC (protobuf, gzip) with JSON transcoding and Swagger, plus gRPC-Web for the browser. REST responses use Brotli/gzip. |
| Storage | SQLite through EF Core. |
| Deployment | Docker Compose with a volume for `/data`. |

Out of scope: Uno client integration and removal of the Weather sample.

## Payload size estimate

About 150 feeds with 5 items a day gives about 750 items. With summaries of 300 to 500 characters that is about 0.75 MB raw and 0.2 to 0.3 MB with protobuf and gzip. Full article bodies would be 7 to 37 MB raw, which is why they are not included.

## Endpoints

gRPC services are defined in `Protos/rssfeed.proto`. Each RPC is also exposed as REST through `google.api.http` annotations. Swagger is at `/swagger` (Development, or `Swagger:Enabled=true`).

| RPC | REST | Notes |
|---|---|---|
| `FeedSearch.Search` | `GET /v1/feeds/search?query=&count=` | `count` defaults to 20, maximum 50. |
| `Subscriptions.Add` | `POST /v1/subscriptions` | Body: `url` (a feed or a page that advertises one), optional `topics`, optional `title`. Idempotent per user. |
| `Subscriptions.List` | `GET /v1/subscriptions` | |
| `Subscriptions.Remove` | `DELETE /v1/subscriptions/{subscription_id}` | Removes the shared feed and its items when nobody else follows it. |
| `Subscriptions.SetCategory` | `PUT /v1/subscriptions/{subscription_id}/category` | Creates the category if needed. |
| `Feeds.GetUpdates` | `GET /v1/updates?days=1` | The bulk call. |
| OpenID Connect | `GET /.well-known/openid-configuration`, `/connect/authorize`, `/connect/token`, `/connect/logout`, `/connect/userinfo` | Handled by OpenIddict. |
| Sign-in pages | `GET/POST /account/login`, `/account/register` | Shown in the browser during the redirect. Registration can be switched off with `Auth:AllowRegistration`. |
| Health | `GET /health` | Anonymous. |

All gRPC services require authentication.

### `GetUpdates` response

- `feeds[]`: metadata for every subscription (title, URLs, icon, category), sent once.
- `categories[]`: each has `stories[]`, newest first.
- `Story`: a `lead` item plus `alternates[]` from other feeds. A story without alternates is a plain item. Items refer to `feeds[]` through `subscription_id`.
- `errors[]`: feeds whose last refresh failed. Their cached items are still returned.
- `summary_is_html` tells the client whether `summary` is plain text or sanitized HTML.

## Data model

- `AppUser` (Identity).
- `Feed` (shared): `Url` (unique), `Title`, `SiteUrl`, `IconUrl`, `ETag`, `LastModified`, `LastFetchedUtc`, `LastError`.
- `FeedItem`: `FeedId`, `Guid` (unique per feed), `Title`, `Link`, `Summary`, `SummaryIsHtml`, `Author`, `ImageUrl`, `PublishedUtc`. Items older than `Feeds:RetentionDays` are purged.
- `Category`: `UserId`, `Name` (unique per user), `IsAuto`. Empty auto categories are removed.
- `Subscription`: `UserId`, `FeedId` (unique per user), `CategoryId`, `CustomTitle`.

## Refresh and cache

1. `GetUpdates` finds the user's feeds whose `LastFetchedUtc` is empty or older than `Feeds:CacheTtl`.
2. Those feeds are refreshed in parallel (`Feeds:MaxConcurrentRefreshes`). A per-feed lock makes concurrent callers wait and then use the fresh cache.
3. A 304 only updates `LastFetchedUtc`. A failure keeps the cached items, records `LastError` and backs off for one TTL.
4. Items inside the `days` window are read from SQLite and clustered into stories.

## Summary handling

`Feeds:SummaryHtml` selects how summaries are stored. It applies when items are fetched, so a change affects new items.

- `Strip` (default): the markup is parsed, script and style content is dropped, entities are decoded, whitespace is collapsed and the text is cut at a word boundary to `Feeds:SummaryMaxLength`.
- `Keep`: the summary is stored as HTML sanitized with an allow-list (`HtmlSanitizer`): no scripts, event handlers, forms or `javascript:` URLs. It is cut to `Feeds:SummaryHtmlMaxLength` and sanitized again, so tags are never left open.

The image URL comes from `media:thumbnail`, `media:content`, an image `enclosure`, or the first `<img>` in the content. Relative URLs are resolved against the item link, and only `http` and `https` URLs are kept.

## Story clustering

`StoryClusterer` runs on read, over the items of the requested window.

1. Text is lowercased, split into words, stripped of stop words and plural `s`. Title words count `Stories:TitleWeight` times (default 3) as much as summary words. HTML summaries are stripped first.
2. Each item becomes an L2-normalized TF-IDF vector (`(1 + ln tf) * (ln((N + 1) / (df + 1)) + 1)`, with IDF computed over the window).
3. Items are processed oldest first. An item joins the existing story with the highest cosine similarity to the story centroid, when that similarity is at least `Stories:SimilarityThreshold` (default 0.5). Otherwise it starts a new story. Candidate stories come from an inverted index.
4. An item only joins a story when it is within `Stories:MaxHoursGap` (default 48 h) of the story's time range, no item from the same feed is in the story, and the group key matches.
5. The lead item is the one with an image, then the longer summary, then the earliest publish time. Alternates are newest first, limited to `Stories:MaxAlternates`.

`Stories:CategoryMode`:

- `LeadItem` (default): cluster across all feeds. The story is listed under the lead item's category.
- `WithinCategory`: cluster only items whose subscriptions share a category.

The thresholds are defaults to tune later. Lower `SimilarityThreshold` groups looser variants of a story and risks merging different stories.

## Configuration

| Key | Default | Meaning |
|---|---|---|
| `ConnectionStrings:Default` | `Data Source=rssfeed.db` | SQLite file. Docker uses `/data/rssfeed.db`. |
| `Database:MigrateOnStartup` | `true` | Applies EF migrations at startup. |
| `Auth:Issuer` | empty | The public address of the API with a trailing slash, for example `https://rss.example.com/`. Tokens carry it, and clients use it as their authority. Set it behind a reverse proxy. |
| `Auth:DisableTransportSecurity` | `false` | Allows the OIDC endpoints over plain HTTP. Only for a TLS-terminating proxy or local development. |
| `Auth:AllowRegistration` | `true` | Shows the create-account page. |
| `Auth:AccessTokenMinutes` / `Auth:RefreshTokenDays` | 60 / 14 | Token lifetimes. |
| `Auth:MinPasswordLength` | 8 | |
| `Auth:KeysPath` | `keys` | Folder for the token signing certificate, created on first start. Docker uses `/data/oidc-keys`. Without a persisted key, a restart would sign everyone out. |
| `Auth:KeyPassword` | unset | Optional password for the signing certificate file. |
| `Auth:Clients` | see `appsettings.json` | Registered public (PKCE) clients with their redirect URIs. `rss-smartfeed-wasm` and `rss-smartfeed-desktop` are the apps, `rss-smartfeed-swagger` is the Swagger UI. |
| `DataProtection:KeysPath` | unset | Persists the keys that protect the sign-in cookie. Set it in Docker (`/data/keys`). |
| `Cors:AllowedOrigins` | empty | Browser origins allowed to call the API. |
| `Swagger:Enabled` | `false` | Swagger outside Development. |
| `Feeds:CacheTtl` | `00:15:00` | Freshness of cached feeds. |
| `Feeds:RetentionDays` | 30 | Item retention. |
| `Feeds:SummaryHtml` | `Strip` | `Strip` or `Keep`. |
| `Feeds:SummaryMaxLength` | 500 | Plain text summary limit. |
| `Feeds:SummaryHtmlMaxLength` | 2000 | HTML summary limit. |
| `Feeds:MaxConcurrentRefreshes` | 8 | |
| `Feeds:MaxResponseBytes` | 5242880 | Largest accepted feed download. |
| `Feeds:FetchTimeoutSeconds` / `Feeds:MaxRedirects` | 15 / 3 | |
| `Feeds:MaxItemsPerFeed` / `Feeds:MaxItemsPerResponse` | 100 / 3000 | Item caps. |
| `Feeds:MaxSubscriptionsPerUser` | 500 | |
| `Feeds:FeedlySearchUrl` / `Feeds:SearchCacheTtl` | Feedly URL / 10 min | |
| `Feeds:AllowPrivateNetworks` | `false` | Test hook. Never enable in production. |
| `Stories:Enabled` | `true` | When false, every item is its own story. |
| `Stories:SimilarityThreshold` | 0.5 | |
| `Stories:MaxHoursGap` | 48 | |
| `Stories:TitleWeight` | 3 | |
| `Stories:CategoryMode` | `LeadItem` | `LeadItem` or `WithinCategory`. |
| `Stories:MaxAlternates` | 10 | |

Environment variables use `__` for nesting, for example `Feeds__SummaryHtml=Keep`.

## Security notes

- Users supply feed URLs and the server fetches them. `NetworkGuard` checks the resolved IP address when the socket connects, so private, loopback, link-local (cloud metadata), CGNAT and unique-local addresses are blocked, including through redirects and DNS rebinding. Only `http` and `https` are accepted.
- Downloads have a timeout, a size limit and a redirect limit. XML is parsed with DTD processing disabled.
- Feed content is untrusted. In `Keep` mode it is sanitized before it is stored.
- Every query is scoped to the signed-in user's id. One user cannot read, change or remove another user's subscriptions.
- Secrets and keys come from environment variables or the `/data` volume, never from source.
- Sign-in uses the authorization code flow with PKCE (required), exact redirect URI matching and no client secrets. An unregistered redirect URI is never followed. The login forms use anti-forgery tokens, and failed logins lock the account after five attempts.
- The signing certificate is a file on the data volume. Anyone who can read the volume can mint tokens, so protect the volume and optionally set `Auth:KeyPassword`.

## Code generation

`Grpc.Tools` generates the server message and service base classes into `obj/` during `dotnet build`. Nothing generated is committed. `Protos/google/api/*.proto` are copies of the annotation files from the JsonTranscoding package and are used as imports only. The test project generates client stubs from the same proto for testing. The Windows and WASM clients can do the same later.

## Running

```
dotnet run --project rss-smartfeed.Api          # https://localhost:7180/swagger
dotnet test rss-smartfeed.Api.Tests
docker compose up --build                       # REST/gRPC-Web on 8080, native gRPC (h2c) on 8081
```

## Images and publishing

Both images are built and published to GitHub Container Registry by GitHub Actions:

| Image | Dockerfile | Workflow |
|---|---|---|
| `ghcr.io/<owner>/rss-smartfeed-api` | `rss-smartfeed.Api/Dockerfile` | `.github/workflows/publish-api.yml` (runs the API tests first) |
| `ghcr.io/<owner>/rss-smartfeed-web` | `rss-smartfeed.Server/Dockerfile` | `.github/workflows/publish-web.yml` |

Pushes to `main` publish `latest` and a `sha-` tag. Tags like `v1.2.3` publish `1.2.3` and `1.2`. Pull requests build the image without pushing. A ready-to-edit deployment is in [docker-compose.sample.yml](docker-compose.sample.yml).

Add a migration after a model change:

```
dotnet ef migrations add <Name> --project rss-smartfeed.Api --output-dir Data/Migrations
```

Try it with Swagger: open `/swagger`, choose Authorize, sign in on the API's login page, then call any endpoint. Swagger uses the `rss-smartfeed-swagger` client with PKCE.

## Task status

| # | Task | Status |
|---|---|---|
| 1 | Project, wiring, spec | Done |
| 2 | Data layer and migration | Done |
| 3 | Authentication | Done |
| 4 | gRPC, transcoding, Swagger, gRPC-Web | Done |
| 5 | Feedly search | Done (unit-tested through a fake provider; the live endpoint was checked once by hand) |
| 6 | Fetcher, parser, HTML handling | Done |
| 7 | Categorization and subscriptions | Done |
| 8a | Story clustering | Done |
| 8 | Cached bulk call | Done |
| 9 | Docker, configuration, docs | Files written. Not run: Docker is not installed on the development machine. |
| 10 | Sample compose and image publishing workflows | Files written. Not run (needs Docker and GitHub). The WASM publish was verified outside Docker with `dotnet publish`. |
| 11 | OpenID Connect provider | Done. The authorization code flow with PKCE, refresh and the login pages are covered by integration tests. |
| 12 | App integration and UI | Done for the code that can be tested here. See [client-app.md](client-app.md). |
