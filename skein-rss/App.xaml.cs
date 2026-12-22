#define BYPASS_LOGIN
using System.Diagnostics.CodeAnalysis;
using SkeinRss.Services.Api;
using SkeinRss.Services.Server;
using SkeinRss.Services.State;
using Uno.Extensions.Authentication.Oidc;
using Uno.Resizetizer;

namespace SkeinRss;

public partial class App : Application
{
    /// <summary>
    /// Initializes the singleton application object. This is the first line of authored code
    /// executed, and as such is the logical equivalent of main() or WinMain().
    /// </summary>
    public App()
    {
        this.InitializeComponent();
    }

    /// <summary>Redirect URI for the desktop and Windows heads. Registered on the server for skein-rss-desktop.</summary>
    private const string DesktopRedirectUri = "http://localhost:52301/authentication-callback";

    protected Window? MainWindow { get; private set; }
    protected IHost? Host { get; private set; }

    [SuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code", Justification = "Uno.Extensions APIs are used in a way that is safe for trimming in this template context.")]
    protected async override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Load the saved/hosted server address before the OIDC authority below reads it.
        await ServerLocation.InitializeAsync();

#if !WINDOWS
        if (!OperatingSystem.IsBrowser())
        {
            // The desktop sign-in broker listens on a random localhost port unless pinned. The server only
            // accepts the redirect URI registered for skein-rss-desktop, so use exactly that one.
            Uno.WinRTFeatureConfiguration.WebAuthenticationBroker.DefaultReturnUri = new Uri(DesktopRedirectUri);
        }
#endif

        var builder = this.CreateBuilder(args)
            // Add navigation support for toolkit controls such as TabBar and NavigationView
            .UseToolkitNavigation()
            .Configure(host => host
#if DEBUG
                // Switch to Development environment when running in DEBUG
                .UseEnvironment(Environments.Development)
#endif
                .UseLogging(configure: (context, logBuilder) =>
                {
                    // Configure log levels for different categories of logging
                    logBuilder
                        .SetMinimumLevel(
                            context.HostingEnvironment.IsDevelopment() ?
                                LogLevel.Information :
                                LogLevel.Warning)

                        // Default filters for core Uno Platform namespaces
                        .CoreLogLevel(LogLevel.Warning);

                    // Uno Platform namespace filter groups
                    // Uncomment individual methods to see more detailed logging
                    //// Generic Xaml events
                    //logBuilder.XamlLogLevel(LogLevel.Debug);
                    //// Layout specific messages
                    //logBuilder.XamlLayoutLogLevel(LogLevel.Debug);
                    //// Storage messages
                    //logBuilder.StorageLogLevel(LogLevel.Debug);
                    //// Binding related messages
                    //logBuilder.XamlBindingLogLevel(LogLevel.Debug);
                    //// Binder memory references tracking
                    //logBuilder.BinderMemoryReferenceLogLevel(LogLevel.Debug);
                    //// DevServer and HotReload related
                    //logBuilder.HotReloadCoreLogLevel(LogLevel.Information);
                    //// Debug JS interop
                    //logBuilder.WebAssemblyLogLevel(LogLevel.Debug);

                }, enableUnoLogging: true)
                .UseConfiguration(configure: configBuilder =>
                    configBuilder
                        .EmbeddedSource<App>()
                        .Section<AppConfig>()
                )
                // Enable localization (see appsettings.json for supported languages)
                .UseLocalization()
                // Register Json serializers (ISerializer and ISerializer)
                .UseSerialization((context, services) => services
                    .AddContentSerializer(context)
                    .AddJsonTypeInfo(WeatherForecastContext.Default.IImmutableListWeatherForecast))
                .UseHttp((context, services) =>
                {
#if DEBUG
                // DelegatingHandler will be automatically injected
                services.AddTransient<DelegatingHandler, DebugHttpHandler>();
#endif
                    services.AddSingleton<IWeatherCache, WeatherCache>();
                    services.AddKiotaClient<WeatherServiceClient>(
                    context,
                    options: new EndpointOptions { Url = context.Configuration["ApiClient:Url"]! }
                    );

                })
                .UseAuthentication(auth => auth.AddOidc(
                    oidc => oidc
                        .Authority(ServerLocation.Current)
                        .ClientId(OperatingSystem.IsBrowser() ? "skein-rss-wasm" : "skein-rss-desktop")
                        .Scope("openid profile email offline_access api")
#if WINDOWS
                        // WebAuthenticationBroker.GetCurrentApplicationCallbackUri() is a UWP API and throws
                        // (0x800706BD) in a WinAppSDK app, so the redirect is set explicitly here. It must
                        // match what LoopbackBrowser listens on and what the server registers for the client.
                        .RedirectUri(DesktopRedirectUri)
                        .PostLogoutRedirectUri(DesktopRedirectUri),
#else
                        .AutoRedirectUriFromWebAuthenticationBroker(),
#endif
                    name: "OidcAuthentication"))
                .ConfigureServices((context, services) =>
                {
                    services.AddSingleton<ILocalState, LocalState>();
                    services.AddSingleton<IRssApi, RssApi>();
                    services.AddSingleton<IFeedStore, FeedStore>();
#if WINDOWS
                    // Replaces Uno's WinUIEx-based sign-in browser, which only works in a packaged app.
                    // Registered after UseAuthentication, so this registration is the one resolved.
                    services.AddSingleton<Duende.IdentityModel.OidcClient.Browser.IBrowser, SkeinRss.Services.Auth.LoopbackBrowser>();
#endif
                })
                .UseNavigation(ReactiveViewModelMappings.ViewModelMappings, RegisterRoutes)
            );
        MainWindow = builder.Window;
#if WINDOWS
        // Frosted glass backdrop (Windows native app only)
        MainWindow.SystemBackdrop = new Microsoft.UI.Xaml.Media.DesktopAcrylicBackdrop();
        // Title bar follows the system light/dark setting like the rest of the app
        MainWindow.AppWindow.TitleBar.PreferredTheme = Microsoft.UI.Windowing.TitleBarTheme.UseDefaultAppMode;
#endif

#if DEBUG
        MainWindow.UseStudio();
#endif
        MainWindow.SetWindowIcon();

        async Task InitialNavigate(IServiceProvider services, INavigator navigator)
        {
            var auth = services.GetRequiredService<IAuthenticationService>();
            bool authenticated;
            try
            {
                authenticated = await auth.RefreshAsync();
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // A Windows API failed while checking the stored session.
                // Treat as signed out and show the login page.
                authenticated = false;
            }
            if (authenticated)
            {
                await navigator.NavigateViewModelAsync<MainModel>(this, qualifier: Qualifiers.ClearBackStack);
            }
            else
            {
                await navigator.NavigateViewModelAsync<LoginModel>(this, qualifier: Qualifiers.ClearBackStack);
            }
        }
        Host = await MainWindow.InitializeNavigationAsync(
            () => Task.FromResult(builder.Build()),
            initialNavigate: InitialNavigate);
    }

    private static void RegisterRoutes(IViewRegistry views, IRouteRegistry routes)
    {
        views.Register(
            new ViewMap<LoginPage, LoginModel>(),
            new ViewMap<MainPage, MainModel>(),
            new ViewMap<SourcesPage, SourcesModel>()
        );

        routes.Register(
            new RouteMap("Login", View: views.FindByViewModel<LoginModel>()),
            new RouteMap("Main", View: views.FindByViewModel<MainModel>(), IsDefault: true),
            new RouteMap("Sources", View: views.FindByViewModel<SourcesModel>())
        );
    }
}
