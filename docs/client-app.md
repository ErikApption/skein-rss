# RSS SmartFeed app (Windows, desktop, WebAssembly)

The Uno Platform app in `rss-smartfeed/` reads feeds from the API described in [api-backend-spec.md](api-backend-spec.md).

## Features

- **Sign in** with OpenID Connect against your server. The browser or system browser opens the API's login page.
- **Today**: stories from the last day, from all followed feeds, one call to the server.
- **Sidebar**: All, then your categories with their feeds. Click one to filter the list.
- **Composite tiles**: when several feeds report the same news, they appear as one tile with the lead item. Expand "N more sources" to open the other versions.
- **Search** box: filters the loaded stories by title, summary and source.
- **Follow sources**: search Feedly's catalog and click a result to follow it, or paste a feed or site address. Each feed starts in an automatic category. You can move a followed source to another category or unfollow it.
- **Read, Read later, Recently read**: opening a story marks it read. "Save for later" keeps a copy. "Mark all as read" applies to the stories on screen. This state is stored on the device only and is not synced between devices.
- **Refresh**: asks the server again. The server only re-fetches feeds older than its cache time.
- **Failed feeds**: a message under the title lists feeds the server could not refresh. Their cached stories still show.

## Choosing the API server

The app needs the address of the API (host and port). It picks the first of these that is set:

| Order | Source | Where it applies |
|---|---|---|
| 1 | The address saved from the sign-in page | All. Type `host:port` or a full URL in the Server field and sign in. The app restarts (the browser reloads) to apply it. |
| 2 | `/client-config.json` from the web host | WebAssembly. The web container serves it from the `Client__ApiBaseUrl` environment variable. |
| 3 | The `RSSSMARTFEED_SERVER` environment variable | Desktop and Windows. |
| 4 | `http://localhost:8080/` | All. |

Addresses without a scheme get `http://` for `localhost`, private network addresses and `.local` names, and `https://` for everything else. Use the same address the API has in `Auth__Issuer` (the trailing slash is added for you).

In Docker Compose, set `Client__ApiBaseUrl` on the `web` service. See [docker-compose.sample.yml](docker-compose.sample.yml).

## How it talks to the server

- The app calls the API over **gRPC-Web** on every platform. Messages are protobuf and gzip compressed. gRPC-Web runs over HTTP/1.1, so it works behind any proxy.
- `rss-smartfeed.ApiClient` generates the typed client from the API's `.proto` at build time. It is a separate library because the WinUI XAML compiler does not see sources generated inside the app project. Nothing generated is committed.
- Every call carries the access token. When the server answers "unauthenticated", the app refreshes the token once and retries. If that fails, the stories page shows a message with a Sign out button.

## Sign-in redirects

The apps are registered with the API as public PKCE clients. The redirect addresses must match exactly.

| App | Client id | Redirect address |
|---|---|---|
| WebAssembly | `rss-smartfeed-wasm` | `<web address>/authentication-callback` |
| Desktop (Skia) | `rss-smartfeed-desktop` | `http://localhost:52301/authentication-callback` (fixed port, loopback listener) |
| Windows (WinUI) | `rss-smartfeed-desktop` | `oidc-auth://callback` is registered, but the Windows head has not been run against a server |

The API registers `localhost:5001`, `localhost:5002` and `localhost:8000` for the web client by default. Add other web addresses with `Auth__Clients__0__RedirectUris__3` and `Auth__Clients__0__PostLogoutRedirectUris__3`.

## Tests

`rss-smartfeed.Client.Tests` covers the app's platform-independent logic: server address parsing, story layout, search, read state and caching. It links the source files instead of referencing the Uno app, so it runs without the UI runtime. The existing `rss-smartfeed.Tests` project loads the whole app and currently fails on machines without the ICU native library.

```
dotnet test rss-smartfeed.Client.Tests
```
