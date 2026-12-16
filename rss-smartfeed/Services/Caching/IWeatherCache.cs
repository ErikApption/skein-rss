using WeatherForecast = RssSmartfeed.Client.Models.WeatherForecast;

namespace RssSmartfeed.Services.Caching;

public interface IWeatherCache
{
    ValueTask<IImmutableList<WeatherForecast>> GetForecast(CancellationToken token);
}
