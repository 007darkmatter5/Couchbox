namespace Couchbox.Apps.Weather;

/// <summary>The one way Weather reaches the internet (tests replace it). Every call is bounded by a timeout.</summary>
public interface IWeatherHttp
{
    Task<string> GetStringAsync(string url, CancellationToken ct);

    Task<(byte[] Bytes, string ContentType)> GetBytesAsync(string url, CancellationToken ct);
}

/// <summary>A lookup that could not be made (no internet, a slow or broken service). Never carries anything but a short reason.</summary>
public sealed class WeatherNetworkException(string message, bool notFound = false) : Exception(message)
{
    public bool NotFound { get; } = notFound;
}

public sealed class WeatherHttp : IWeatherHttp
{
    public const string UserAgent = "CouchboxWeather/1.0 (+https://github.com/007darkmatter5/Couchbox)";

    private readonly HttpClient _http;

    public WeatherHttp(HttpClient? http = null)
    {
        _http = http ?? new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(20);
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        }

        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/geo+json, application/json, image/png, */*");
    }

    public async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        var (bytes, _) = await GetBytesAsync(url, ct);
        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    public async Task<(byte[] Bytes, string ContentType)> GetBytesAsync(string url, CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                throw new WeatherNetworkException("not found", notFound: true);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new WeatherNetworkException($"HTTP {(int)response.StatusCode}");
            }

            if (response.Content.Headers.ContentLength is > 8_000_000)
            {
                throw new WeatherNetworkException("too large");
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            return (bytes, response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or System.Net.Sockets.SocketException && !ct.IsCancellationRequested)
        {
            throw new WeatherNetworkException(e.GetType().Name);
        }
    }
}
