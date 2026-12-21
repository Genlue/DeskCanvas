namespace DeskWidgets.Models;

public record WeatherModel
{
    public string CityName { get; init; } = string.Empty;
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public bool UseFahrenheit { get; init; } = false;
}
