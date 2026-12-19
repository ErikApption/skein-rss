namespace RssSmartfeed.Presentation;
public partial record MainModel
{
    private readonly IAuthenticationService _authentication;
    private readonly IFeedService _feeds;

    public MainModel(
        IStringLocalizer localizer,
        IOptions<AppConfig> appInfo,
        IAuthenticationService authentication,
        IFeedService feeds,
        INavigator navigator)
    {
        _authentication = authentication;
        _feeds = feeds;
        Title = "Main";
        Title += $" - {localizer["ApplicationName"]}";
        Title += $" - {appInfo?.Value?.Environment}";
    }

    public string? Title { get; }

    public IListFeed<FeedItem> Articles => ListFeed.Async(_feeds.GetItemsAsync);

    public async ValueTask Logout(CancellationToken token)
    {
        await _authentication.LogoutAsync(token);
    }
}
