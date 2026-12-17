namespace Recs.Application.Models;

/// <summary>
/// Live weather snapshot for an Isle of Man coordinate (sourced from Open-Meteo WMO codes).
/// </summary>
public sealed record WeatherSnapshot(
    double TemperatureC,
    double PrecipitationMm,
    double WindSpeedKmh,
    int WeatherCode,
    DateTimeOffset FetchedAt)
{
    public bool IsPoorOutdoorWeather =>
        PrecipitationMm >= 0.3 ||
        WindSpeedKmh >= 40.0 ||
        WeatherCode >= 51;

    public bool IsGoodOutdoorWeather =>
        !IsPoorOutdoorWeather &&
        WindSpeedKmh < 30.0 &&
        WeatherCode is >= 0 and <= 3;

    public string Summary => DescribeWmoCode(WeatherCode);

    public string Icon => IconForWmoCode(WeatherCode, WindSpeedKmh);

    public static string DescribeWmoCode(int code) => code switch
    {
        0 => "Clear sky",
        1 => "Mainly clear",
        2 => "Partly cloudy",
        3 => "Overcast",
        45 or 48 => "Foggy",
        51 or 53 or 55 => "Drizzle",
        56 or 57 => "Freezing drizzle",
        61 => "Light rain",
        63 => "Moderate rain",
        65 => "Heavy rain",
        66 or 67 => "Freezing rain",
        71 or 73 or 75 or 77 => "Snow",
        80 or 81 or 82 => "Rain showers",
        85 or 86 => "Snow showers",
        95 or 96 or 99 => "Thunderstorm",
        _ => "Changeable"
    };

    public static string IconForWmoCode(int code, double windSpeedKmh)
    {
        if (code >= 95) return "⛈️";
        if (code is >= 71 and <= 77 or 85 or 86) return "❄️";
        if (code >= 51) return "🌧️";
        if (windSpeedKmh >= 40.0) return "💨";
        if (code is 45 or 48) return "🌫️";
        if (code == 0) return "☀️";
        if (code is 1 or 2) return "⛅";
        return "☁️";
    }
}
