using System.Text.RegularExpressions;
using NoPonto.Application.Health;

namespace NoPonto.Application.GPS;

// VLT na ITS: cada registro é um validador, não o veículo. Agrupa por
// veículo, posição por mediana com descarte de outlier e linha/sentido
// por maioria. Sem consenso, o veículo não publica.
public sealed partial class VltItsGpsSource(GpsDatarioClient client, TimeProvider clock,
    ILogger<VltItsGpsSource> logger, TransportSourceHealth? health = null) : IStatusGpsSource
{
    public string Name => GpsSourceNames.VltIts;

    public async Task<IReadOnlyList<GpsObservation>> GetPositionsAsync(CancellationToken ct)
        => (await ((IStatusGpsSource)this).GetResultAsync(ct)).Observations;

    async Task<GpsSourceReadResult> IStatusGpsSource.GetResultAsync(CancellationToken ct)
    {
        var start = clock.GetTimestamp();
        try
        {
            var now = clock.GetUtcNow();
            var minute = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero);
            var records = new List<GpsDatarioVehicleDto>();
            foreach (var m in new[] { minute, minute.AddMinutes(-1) })
            {
                var page = await client.BuscarTodasPaginasAsync(new GpsDatarioQuery(m, Modo: "vlt", Limit: 5000), ct);
                records.AddRange(page.Data);
            }
            var observations = Aggregate(records, now);
            var status = observations.Count > 0 ? StatusFonteGps.Sucesso : StatusFonteGps.Vazio;
            var result = new GpsSourceReadResult(status, observations, clock.GetElapsedTime(start));
            health?.Record(TransportFeed.Vlt, result);
            logger.LogInformation("VLT ITS registros={records} veiculos={vehicles}", records.Count, observations.Count);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Falha na leitura VLT da ITS.");
            var result = new GpsSourceReadResult(StatusFonteGps.Falha, [], clock.GetElapsedTime(start), "vlt_its_failed");
            health?.Record(TransportFeed.Vlt, result);
            return result;
        }
    }

    internal static IReadOnlyList<GpsObservation> Aggregate(IEnumerable<GpsDatarioVehicleDto> records, DateTimeOffset now)
    {
        var result = new List<GpsObservation>();
        foreach (var group in records.Where(r => !string.IsNullOrWhiteSpace(r.IdVeiculo)
                     && r.Latitude is not null && r.Longitude is not null && r.TimestampGps is not null
                     && r.TimestampGps <= now.AddSeconds(60) && r.TimestampGps >= now.AddMinutes(-3))
                 .GroupBy(r => r.IdVeiculo!.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            var items = group.ToList();
            var lat = Median(items.Select(x => x.Latitude!.Value));
            var lon = Median(items.Select(x => x.Longitude!.Value));
            // Outlier: validador longe da mediana do próprio veículo.
            var close = items.Where(x => Haversine(x.Latitude!.Value, x.Longitude!.Value, lat, lon) <= 300).ToList();
            if (close.Count < Math.Max(2, items.Count / 3)) continue;
            lat = Median(close.Select(x => x.Latitude!.Value));
            lon = Median(close.Select(x => x.Longitude!.Value));
            var service = Majority(close.Select(x => LineCode(x.Servico)));
            if (service is null) continue;
            var direction = Majority(close.Select(x => NormalizeDirection(x.Sentido)));
            result.Add(new GpsObservation
            {
                VehicleId = "VLT-" + group.Key,
                OriginalVehicleId = group.Key,
                Latitude = lat,
                Longitude = lon,
                GpsTimestamp = close.Max(x => x.TimestampGps!.Value),
                SpeedKmh = 0,
                ServiceCode = service,
                DirectionId = direction,
                Source = GpsSourceNames.VltIts,
                Provider = "ITS_VLT",
                Modal = GpsModalNames.Vlt,
                ReceivedAtUtc = now,
            });
        }
        return result.OrderBy(x => x.VehicleId, StringComparer.Ordinal).ToArray();
    }

    private static string? LineCode(string? servico)
    {
        if (string.IsNullOrWhiteSpace(servico)) return null;
        var match = LineRegex().Match(servico);
        var n = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
        return match.Success ? "VLT-" + n : null;
    }

    private static string? NormalizeDirection(string? sentido) => sentido?.Trim().ToLowerInvariant() switch
    {
        "ida" or "0" => "0",
        "volta" or "1" => "1",
        _ => null,
    };

    private static string? Majority(IEnumerable<string?> values) => values
        .Where(x => x is not null).GroupBy(x => x!).OrderByDescending(g => g.Count())
        .Select(g => g.Key).FirstOrDefault();

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2]
            : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
    }

    private static double Haversine(double lat1, double lon1, double lat2, double lon2)
    {
        const double r = 6371000;
        var dp = (lat2 - lat1) * Math.PI / 180; var dl = (lon2 - lon1) * Math.PI / 180;
        var h = Math.Pow(Math.Sin(dp / 2), 2) + Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) * Math.Pow(Math.Sin(dl / 2), 2);
        return 2 * r * Math.Asin(Math.Sqrt(h));
    }

    [GeneratedRegex(@"(\d)\s*$|linha\s*(\d)", RegexOptions.IgnoreCase)]
    private static partial Regex LineRegex();
}
