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
- **Tags.** Each article gets up to three topics (AI, Football, Markets, Gaming, Elections, Movies and about 60 more) and up to three places, from language models that run on your server. The tags show under the headline, each in its own color, places with a pin (see [Tags](#tags)).
- Inter, self-hosted.

Read, saved and recently read lists are kept on the server, per account, in the `ArticleInteractions` table (opened, marked read, saved for later). Every device you are signed in on shows the same state, and a change on one device appears on the others within a moment. Following or unfollowing a source updates the other devices too. This works inside one server process; running several instances would need a shared channel for the change notices. Saved stories are kept past `Feeds:RetentionDays`. State that older versions kept in the browser is moved to the server the first time you open the app.

## Clustered items
When several outlets cover the same event, a plain feed reader shows you the same story once per outlet. Skein RSS groups those items into a single card:
- The **major source** is on top, with its icon, preview image and summary.
- The **other sources** are listed below it with their icon, name and headline. A card shows three of them and folds the rest into "N more sources".
- Each feed contributes at most one item to a card, so a feed that posts twice about a topic does not crowd out other sources.

Grouping is done locally on your server by comparing titles and summaries. No external service is called. See [Story clustering](#story-clustering) for how it works and how to tune it.

## Tags

Every article gets **topic** tags and **place** tags, shown under its headline. Each tag has its own color. Places have a pin. Three models do the work, on the CPU with ONNX Runtime, on your server. No text is sent anywhere. They read the title and the start of the summary.

1. **Coarse class**, by [textattack/distilbert-base-uncased-ag-news](https://huggingface.co/textattack/distilbert-base-uncased-ag-news): World, Sports, Business or Sci/Tech. It is not shown. It only picks which topics step 2 tries, which makes step 2 about four times cheaper.
2. **Topics**, by [MoritzLaurer/DeBERTa-v3-base-mnli-fever-anli](https://huggingface.co/MoritzLaurer/DeBERTa-v3-base-mnli-fever-anli), a zero-shot model: it checks the article against a sentence per topic ("This text is about soccer.") and scores each from 0 to 1. Only the topics of the coarse class and the topics of any class are tried. Topics scoring at least `Tagging:TopicThreshold` become tags, the best three first. When none is sure enough, the article gets no topic.
3. **Places**, by [dslim/bert-base-NER](https://huggingface.co/dslim/bert-base-NER), a named entity model. Only locations are kept, people and organizations are not. Places are shown as written, each once, the most mentioned first. Common variants get one name ("U.S.", "US" and "USA" are "United States") from the built-in `Services/Tagging/place-aliases.json`.

**Background work.** Refreshing feeds never waits for the models. New items show at once without tags. A background worker tags waiting items, newest first, `Tagging:MaxItemsPerRun` at a time, and the open pages update when it is done. It runs when a refresh brings new items and every `Tagging:WorkerInterval`. After a full batch it carries on at once, so a backlog drains newest first. One model runs at a time, on half of the CPU cores. An item takes about 0.7 seconds on a desktop CPU, so a first run over 400 items takes about five minutes. An item whose tagging fails is tried again, `Tagging:MaxAttempts` times in all.

**Making the model files.** The models are not in the repository, and two of them only exist as PyTorch weights, so convert them once:

```
pip install torch transformers onnx onnxscript onnxruntime sentencepiece protobuf
python tools/export_tagger_model.py            # all three models, to SkeinRss/models
python tools/export_tagger_model.py --model nli --small   # optional: a smaller, less exact topic model
```

| Folder | Model | Size |
| --- | --- | --- |
| `SkeinRss/models/ag-news` | coarse class | about 65 MB |
| `SkeinRss/models/deberta-nli` | topics | about 445 MB (`--small`: 245 MB, scores off by about 0.05) |
| `SkeinRss/models/ner` | places | about 110 MB |

A missing model is skipped, with one line in the log: without the topic model there are only places, without the place model only topics, and without both no tags. Items tagged while a model was missing are not tagged again when it is added. `tools/make_golden_files.py` writes the Python reference outputs the tests compare the .NET code with.

**Docker.** The image looks in `/data/models/ag-news`, `/data/models/deberta-nli` and `/data/models/ner`. Run the script with `--out` pointing at a folder you then copy into the volume: `docker cp <out>/. <container>:/data/models`.

**Topics.** The built-in list is `SkeinRss/Services/Tagging/topics.json`: news, business and finance, sports, technology and AI, science, gaming, entertainment, lifestyle. To use your own, copy it, edit it, and set `Tagging:TopicsPath` to the copy. Each topic has:

```json
{ "name": "Football", "parent": "Sports", "hypothesis": "This text is about soccer." }
```

- `name` is the tag. Names must be unique.
- `parent` is the coarse class (World, Sports, Business, Sci/Tech) the topic belongs to. Leave it out for topics that fit any article, such as Health or Gaming.
- `hypothesis` is the sentence the model checks. It defaults to "This text is about {name}.". Keep it to one plain idea: lists such as "politics or government" make the model agree with almost anything.

The app refuses to start with a topics file that has duplicate names, empty names or unknown parents, and says which.

**Colors.** Topics are colored by their place in the list, stepping around the color wheel by the golden angle, so neighbors never look alike. Places get a color from their name. Text colors are adjusted to read on the light and dark theme.

**Accuracy.** Zero-shot topics are good, not perfect. The model is often very sure about related topics (a hockey game can also score Motorsport), and the coarse class sometimes sends an article to the wrong group of topics. Raise `Tagging:TopicThreshold` for fewer, surer topics. The place model was trained on news from the 1990s and misses some places, and names such as "Washington" are not told apart.

### Later: places by country

Places are tags as written: "Kyiv" and "Ukraine" are two tags, and so are "Paris" and "France". A later version could map each place to its country (and continent) with a gazetteer, a list of place names with their country, such as the [GeoNames](https://www.geonames.org/) cities file:

- It would plug in after `OnnxPlaceExtractor`, where `PlaceNames` normalizes the names today, and could show "Kyiv · Ukraine" or tag the country only.
- It needs a data file shipped with the app (GeoNames' cities over 15,000 people is about 25,000 places, a few MB) and a license note (CC BY).
- Names are ambiguous: Paris, Texas; Georgia the country or the state; Washington the city, the state or a person. A simple rule (the most populous match, or the country already named in the article) gets most of them right, but not all.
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
      - skein-data:/data                   # SQLite database, sign-in keys, tagging models in /data/models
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
| `SkeinRss/Services` | Feed fetching and refresh, story clustering, article tagging (`Services/Tagging`), subscriptions, updates |
| `tools` | `export_tagger_model.py`, which makes the tagging model files, and `make_golden_files.py`, which makes the reference outputs the tests use |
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
| `Tagging:ModelPath` / `TopicModelPath` / `PlaceModelPath` | `models/ag-news` / `models/deberta-nli` / `models/ner` | Model folders. Relative to the project folder (`/app` in Docker, where the image sets `/data/models/...`). |
| `Tagging:TopicsPath` | unset | Your own topics file. Unset uses the built-in `topics.json`. |
| `Tagging:TopicThreshold` | 0.7 | How sure (0 to 1) the topic model must be for a tag. |
| `Tagging:MaxTopics` / `Tagging:MaxPlaces` | 3 / 3 | Tags per article. |
| `Tagging:MaxItemsPerRun` / `Tagging:WorkerInterval` | 25 / `00:01:00` | Items per background run, and how often the worker looks for untagged items. Zero turns the worker off. |
| `Tagging:MaxAttempts` | 3 | Failed runs before an item is left untagged. |
| `Tagging:Labels` | World, Sports, Business, Sci/Tech | The coarse class of each output of the AG News model, in order. Topic `parent` values refer to these. |
| `Tagging:MaxTokens` / `Tagging:BatchSize` | 128 / 16 | Longest text a model reads, and texts per model call. |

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
