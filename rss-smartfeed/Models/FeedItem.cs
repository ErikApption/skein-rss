namespace RssSmartfeed.Models;

public record FeedItem(
    string Title,
    string Summary,
    string Source,
    Uri Link,
    Uri? ImageUrl,
    DateTimeOffset Published,
    string DateHeader,
    bool ShowDateHeader,
    string Age);
