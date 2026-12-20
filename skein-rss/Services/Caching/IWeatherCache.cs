using WeatherForecast = SkeinRss.Client.Models.WeatherForecast;

namespace SkeinRss.Services.Caching;

public interface IWeatherCache
{
    ValueTask<IImmutableList<WeatherForecast>> GetForecast(CancellationToken token);
}
