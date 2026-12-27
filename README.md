# Skein RSS
A self-hosted Open Source web feed reader built with Blazor on ASP.NET Core and [Blazor Blueprint](https://blazorblueprintui.com/) components.

<img width="1190" height="965" alt="image" src="https://github.com/user-attachments/assets/989d30d8-2531-40db-9108-b4e289a1dd94" />

## Why Skein RSS

Unlike online rss readers, Skein RSS doesn't limit the number of feeds you can follow on their free plans and charge a subscription for more. Skein RSS has no plans, tiers or paywalls. You run it on your own machine or server, and your feeds and accounts stay in your own database.

I decided to build this reader because:
- Loved the clustered RSS items from [SmartLauncher](https://www.smartlauncher.net/) on Android - same stories from multiple sources become a single item
- Online RSS readers do not cluster stories
- Online RSS readers require another subscription to track multiple feeds

## Features
- **Clustered items.** The same news from several feeds appears as one card (see [Clustered items](#clustered-items)).
- **No plan limits.** Follow as many feeds as you like. The only cap is `Feeds:MaxSubscriptionsPerUser`, a safety setting you control (default 500).
- **Self-hosted, no subscription.** Run it with `dotnet run` or Docker. There is no account with a vendor and nothing to pay for.
- Today, All, categories and single feeds.
- Search, mark all read, save for later, recently read, light and dark theme.
- Follow sources by searching Feedly's public index or by feed or site address, and move them between categories.
- **Tags.** Each article gets a tag (World, Sports, Business or Sci/Tech) from a small language model that runs on your server. The tag shows under the headline, each in its own color (see [Tags](#tags)).
- Inter, self-hosted.

Read, saved and recently read lists are kept on the server, per account, in the `ArticleInteractions` table (opened, marked read, saved for later). Every device you are signed in on shows the same state, and a change on one device appears on the others within a moment. Following or unfollowing a source updates the other devices too. This works inside one server process; running several instances would need a shared channel for the change notices. Saved stories are kept past `Feeds:RetentionDays`. State that older versions kept in the browser is moved to the server the first time you open the app.

## Clustered items
When several outlets cover the same event, a plain feed reader shows you the same story once per outlet. Skein RSS groups those items into a single card:
- The **major source** is on top, with its icon, preview image and summary.
- The **other sources** are listed below it with their icon, name and headline. A card shows three of them and folds the rest into "N more sources".
- Each feed contributes at most one item to a card, so a feed that posts twice about a topic does not crowd out other sources.

Grouping is done locally on your server by comparing titles and summaries. No external service is called. See [Story clustering](#story-clustering) for how it works and how to tune it.

## Tags

A tag is chosen from the title and the start of the summary by [textattack/distilbert-base-uncased-ag-news](https://huggingface.co/textattack/distilbert-base-uncased-ag-news), a DistilBERT classifier trained on the AG News dataset. It runs on the CPU with ONNX Runtime, on your server. No text is sent anywhere. New items are tagged when their feed is refreshed. Items that were fetched before tagging was set up are tagged on the next refresh of their feed.

- **The model is not in the repository.** The Hugging Face repository only has PyTorch weights, so convert them once: `pip install torch transformers onnx onnxscript onnxruntime`, then `python tools/export_tagger_model.py`. This writes `model.onnx` (8 bit quantized, about 65 MB) and `vocab.txt` to `SkeinRss/models/ag-news`. Without these files the app runs as before and shows no tags. The log says so once.
- **Docker.** The image looks in `/data/models/ag-news`. Run the script with that folder as its output, or copy the files into the volume: `docker cp <output-dir>/. <container>:/data/models/ag-news`.
- **Colors.** The four tags are spread evenly around the color wheel, so each looks different. A tag from a changed `Tagging:Labels` list gets a color from a hash of its name. Text colors are adjusted to read on the light and dark theme.
- **Four tags only.** The model knows four classes. `Tagging:Labels` names them, in the model's output order.

## Run
```
dotnet run --project SkeinRss      # http://localhost:5180 (https://localhost:7180)
dotnet test
```
Open the address, choose **Create one** on the sign-in page, then use **Follow sources**.

To build and run from source with Docker: `docker compose up --build`, then open http://localhost:8080.

## Run the published image
Save this as `docker-compose.yml`, run `docker compose up -d`, then open http://localhost:8080.

```yaml
services:
  skein-rss:
    image: ghcr.io/erikapption/skein-rss:latest
    restart: unless-stopped
    ports:
      - "8080:8080"
    environment:
      Auth__AllowRegistration: "true"      # set to false once your accounts exist
      Feeds__CacheTtl: "00:15:00"
      Feeds__SummaryHtml: "Strip"          # Strip | Keep (sanitized HTML)
      Stories__SimilarityThreshold: "0.3"  # lower groups looser variants of a story
      Stories__CategoryMode: "LeadItem"    # LeadItem | WithinCategory
    volumes:
      - skein-data:/data                   # SQLite database and the keys that protect sign-in cookies
    healthcheck:
      test: ["CMD-SHELL", "bash -c 'exec 3<>/dev/tcp/127.0.0.1/8080 && printf \"GET /health HTTP/1.0\\r\\n\\r\\n\" >&3 && grep -q 200 <&3'"]
      interval: 30s
      timeout: 5s
      retries: 3
volumes:
  skein-data:
```

- Your data lives in the `skein-data` volume, so it survives `docker compose pull` and container upgrades.
- Pin a version such as `:1.2` instead of `:latest` if you want to choose when to upgrade.
- The container speaks plain HTTP. For anything beyond localhost, put a reverse proxy with TLS in front of it, and let it pass WebSocket upgrades. The reader keeps a WebSocket open to each browser.
- Any setting in [Configuration](#configuration) can be added under `environment`, with `__` in place of `:`.

## Layout

| Path | What it is |
| --- | --- |
| `SkeinRss/Components` | Razor pages and layout. `Pages/Stories`, `Pages/Sources`, `Shared/StoryCard`, `Layout/SidebarNav`, `Account/*` |
| `SkeinRss/Reader` | What the UI reads and changes. Turns updates into story cards and applies the read state kept on the server, and tells your other devices about changes |
| `SkeinRss/Services` | Feed fetching and refresh, story clustering, article tagging, subscriptions, updates |
| `tools` | `export_tagger_model.py`, which makes the tagging model files |
| `SkeinRss/Data` | EF Core model and migrations (SQLite) |
| `SkeinRss.Tests/Components` | bUnit tests of the components and pages |
| `SkeinRss.Tests/Unit`, `Integration` | Services, clustering, and the sign-in pages over HTTP |

## Story clustering

`StoryClusterer` groups the items of the requested window into stories.

1. `LuceneTermExtractor` turns each title and summary into terms with the [Lucene.NET](https://lucenenet.apache.org/) analyzers: Unicode tokenizing, the language's stop words and its stemmer. The language is guessed per item by counting stop words of English, German, French, Spanish, Italian, Portuguese, Dutch and Russian. English is the default. Chinese, Japanese and Korean are split into pairs of characters. HTML summaries are stripped first.
2. Each item becomes an L2-normalized TF-IDF vector. Title terms count `Stories:TitleWeight` times (default 3) as much as summary terms.
3. Items are processed oldest first. An item joins the story whose centroid is most similar (cosine), when that is at least `Stories:SimilarityThreshold`. It only joins when it is within `Stories:ClusterWindowDays` (default 7, a whole week) of the story, and no item from the same feed is already in it.
4. The major source (lead) is the most recent item. When several share the same time, the one with a preview image wins, then the fullest summary. The others are newest first, up to `Stories:MaxAlternates`. A card shows three of them and folds the rest into "N more sources".

`Stories:CategoryMode` is `LeadItem` (cluster across all feeds, list the story under the lead's category) or `WithinCategory`.

## Configuration

Set these in `appsettings.json` or as environment variables (`Feeds__CacheTtl`, and so on).

| Setting | Default | Meaning |
| --- | --- | --- |
| `ConnectionStrings:Default` | `Data Source=rssfeed.db` | SQLite file. Docker uses `/data/rssfeed.db`. |
| `Database:MigrateOnStartup` | `true` | Applies EF migrations at startup. |
| `DataProtection:KeysPath` | unset | Persists the keys that protect the sign-in cookie, so people stay signed in across restarts. Docker uses `/data/keys`. |
| `Auth:AllowRegistration` | `true` | Shows the create-account page. Turn it off once your accounts exist. |
| `Auth:MinPasswordLength` | 8 | |
| `Feeds:CacheTtl` | `00:15:00` | How long fetched feeds count as fresh. |
| `Feeds:RetentionDays` | 30 | Item retention. |
| `Feeds:SummaryHtml` | `Strip` | `Strip` stores plain text. `Keep` stores HTML sanitized with an allow-list. |
| `Feeds:SummaryMaxLength` / `Feeds:SummaryHtmlMaxLength` | 500 / 2000 | Summary limits. |
| `Feeds:MaxConcurrentRefreshes` | 8 | |
| `Feeds:MaxResponseBytes` | 5242880 | Largest accepted feed download. |
| `Feeds:FetchTimeoutSeconds` / `Feeds:MaxRedirects` | 15 / 3 | |
| `Feeds:MaxItemsPerFeed` / `Feeds:MaxItemsPerResponse` | 100 / 3000 | Item caps. |
| `Feeds:MaxSubscriptionsPerUser` | 500 | |
| `Stories:Enabled` | `true` | When false, every item is its own story. |
| `Stories:SimilarityThreshold` | 0.3 | Lower groups looser variants of a story and risks merging different stories. Higher keeps only near-identical headlines together. |
| `Stories:ClusterWindowDays` | 7 | How many days apart the items of one story may be published. |
| `Stories:TitleWeight` / `Stories:MaxAlternates` | 3 / 10 | |
| `Stories:CategoryMode` | `LeadItem` | `LeadItem` or `WithinCategory`. |

Tagging settings:

| Setting | Default | Meaning |
| --- | --- | --- |
| `Tagging:Enabled` | `true` | Turns tagging off. |
| `Tagging:ModelPath` | `models/ag-news` | Folder with `model.onnx` and `vocab.txt`. Relative to the project folder (`/app` in Docker, where the image sets `/data/models/ag-news`). |
| `Tagging:Labels` | World, Sports, Business, Sci/Tech | The tag for each model output, in order. |
| `Tagging:MaxTokens` / `Tagging:BatchSize` | 128 / 16 | Longest text the model reads, and articles per model call. |

## Docker image

`.github/workflows/docker.yml` runs the tests, then builds `SkeinRss/Dockerfile` for `linux/amd64` and `linux/arm64`.

- Pull requests: the image is built to check it, and nothing is pushed.
- Pushes to `main`: published as `ghcr.io/<owner>/skein-rss:latest` and `:sha-<commit>`.
- Tags `v1.2.3`: also published as `:1.2.3` and `:1.2`.

Each pushed image gets a signed build provenance attestation. The workflow uses the repository's `GITHUB_TOKEN`, so no secret needs to be set up. New packages on ghcr.io start private. To pull without logging in, make the package public under the repository's **Packages** settings.

The container listens on port 8080 and keeps its database and keys in the `/data` volume. Put a TLS proxy in front, and let it pass WebSocket upgrades. See [docs/docker-compose.sample.yml](docs/docker-compose.sample.yml).

## Security notes

- Users supply feed URLs and the server fetches them. `NetworkGuard` checks the resolved address when the socket connects, so private, loopback, link-local (cloud metadata), CGNAT and unique-local addresses are blocked, including through redirects and DNS rebinding. Only `http` and `https` are accepted.
- Downloads have a timeout, a size limit and a redirect limit. XML is parsed with DTD processing disabled.
- Feed content is untrusted. Razor encodes it when it is shown, links and images must be `http` or `https`, and in `Keep` mode summaries are sanitized before they are stored.
- Every query is scoped to the signed-in user's id. One user cannot read, change or remove another user's subscriptions.
- Sign-in forms use antiforgery tokens, failed sign-ins lock the account after five attempts, and return addresses must be paths on this site.
