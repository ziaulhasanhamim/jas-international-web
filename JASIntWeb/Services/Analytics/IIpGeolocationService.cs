namespace JASIntWeb.Services.Analytics;

public sealed record GeoLocationResult(string? City, string? Country);

public interface IIpGeolocationService
{
    Task<GeoLocationResult?> ResolveAsync(string? ipAddress, CancellationToken ct = default);
}
