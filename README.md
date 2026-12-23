# Skein RSS

A web feed reader. ASP.NET Core serves a Blazor Server interface built with [ShadCn.Blazor](https://www.shadcn-blazor.dev/) components, plus the gRPC and REST API behind it.

- Today, All, categories and single feeds, with stories from several feeds grouped into one tile.
- Search, mark all read, save for later, recently read, light and dark theme.
- Follow sources by searching Feedly's public index or by feed or site address, and move them between categories.
- Inter, self-hosted.

Read, saved and recently read lists are kept in the browser (`localStorage`), per account. The database has no table for them, so they do not follow you to another browser.

## Run

```
dotnet run --project SkeinRss      # http://localhost:5180 (https://localhost:7180)
dotnet test
```

Open the address, choose **Create one** on the sign-in page, then use **Follow sources**. Swagger is at `/swagger` in Development.

## Layout

| Path | What it is |
| --- | --- |
| `SkeinRss/Components` | Razor pages and layout: `Pages/Stories`, `Pages/Sources`, `Layout/SidebarNav` |
| `SkeinRss/Reader` | What the UI reads and changes. Turns updates into tiles, applies the browser-side read state |
| `SkeinRss/Services` | Feed fetching, refresh, story clustering, subscriptions, updates. Shared by the UI and the gRPC API |
| `SkeinRss/GrpcServices`, `Protos` | gRPC services with JSON transcoding (REST) and gRPC-Web |
| `SkeinRss/Auth` | OpenID Connect provider (OpenIddict), ASP.NET Core Identity, sign-in pages |
| `SkeinRss/Data` | EF Core model and migrations (SQLite) |
| `SkeinRss.Tests` | Unit and integration tests |

- [Backend and API](docs/api-backend-spec.md): sign-in (OpenID Connect), feed search, subscriptions, cached feeds, composite stories, Docker.
- [Sample Docker Compose](docs/docker-compose.sample.yml)
