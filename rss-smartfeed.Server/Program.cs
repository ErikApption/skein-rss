using System.Text.Json.Serialization.Metadata;
using RssSmartfeed.DataContracts.Serialization;
using Uno.Wasm.Bootstrap.Server;

try
{
    var builder = WebApplication.CreateBuilder(args);

    // Configure the JsonOptions to use the generated WeatherForecastContext
    builder.Services.Configure<JsonOptions>(options =>
        options.JsonSerializerOptions.TypeInfoResolver = JsonTypeInfoResolver.Combine(
            WeatherForecastContext.Default
        ));
    // Configure the RouteOptions to use lowercase URLs
    builder.Services.Configure<RouteOptions>(options =>
        options.LowercaseUrls = true);

    // Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen(c =>
    {
        // Include XML comments for all included assemblies
        Directory.EnumerateFiles(AppContext.BaseDirectory, "*.xml")
            .Where(x => x.Contains("RssSmartfeed")
                && File.Exists(Path.Combine(
                    AppContext.BaseDirectory,
                    $"{Path.GetFileNameWithoutExtension(x)}.dll")))
            .ToList()
            .ForEach(path => c.IncludeXmlComments(path));
    });

    var app = builder.Build();

    // Configure the HTTP request pipeline.
    if (app.Environment.IsDevelopment())
    {
        app.UseSwagger();
        app.UseSwaggerUI();
    }

    app.UseHttpsRedirection();

    app.UseUnoFrameworkFiles();
    app.MapFallbackToFile("index.html");

    app.MapWeatherApi();

    // Tells the hosted WebAssembly app which API server to use. Set Client__ApiBaseUrl (for example in
    // docker compose) to the address browsers use to reach the API. Empty means the app decides.
    app.MapGet("/client-config.json", (IConfiguration configuration, HttpContext http) =>
    {
        http.Response.Headers.CacheControl = "no-store";
        var url = configuration["Client:ApiBaseUrl"];
        return Results.Text(
            $$"""{"apiBaseUrl":{{System.Text.Json.JsonSerializer.Serialize(string.IsNullOrWhiteSpace(url) ? null : url)}}}""",
            "application/json");
    });
    app.UseStaticFiles();

    await app.RunAsync();
}
catch (Exception ex)
{
    Console.Error.WriteLine("Application terminated unexpectedly");
    Console.Error.WriteLine(ex);
#if DEBUG
    if (System.Diagnostics.Debugger.IsAttached)
    {
        System.Diagnostics.Debugger.Break();
    }
#endif
}
