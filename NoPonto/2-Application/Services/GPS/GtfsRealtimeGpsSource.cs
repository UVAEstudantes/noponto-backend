using NoPonto.Application.PhysicalPresence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace NoPonto.Application.GPS;

public sealed record GtfsRouteMapping(string RouteId, Guid LinhaId, string Codigo, bool Brt,
    bool ModalValidated = true, string[]? Directions = null);

public interface IGtfsRealtimeRouteLookup
{
    Task<IReadOnlyList<GtfsRouteMapping>> FindAsync(string[] routeIds, CancellationToken ct);
}

internal interface ISnapshotGpsSource : IStatusGpsSource { }

public sealed class GtfsRealtimeGpsSource : ISnapshotGpsSource
{
    private readonly PhysicalDiagnostics? _diagnostics;
    private readonly PhysicalNetworkEvaluation? _evaluation;
    private readonly string _modal;
    private readonly GtfsRealtimeGpsClient _client;
    private readonly IGtfsRealtimeRouteLookup _lookup;
    private readonly GtfsRealtimeGpsOptions _options;
    private readonly ILogger<GtfsRealtimeGpsSource> _logger;
    private readonly SemaphoreSlim _readGate = new(1, 1);
    private GtfsParsedSnapshot? _mappedSnapshot;
    private IReadOnlyList<GpsObservation>? _mappedObservations;
    private DateTimeOffset _mappingExpires;
    private DateTimeOffset? _lastHttpSnapshot;
    private readonly NoPonto.Application.PhysicalPresence.PhysicalLocationShadow? _physicalShadow;
    private readonly NoPonto.Application.PhysicalPresence.UnifiedLocation? _unified;
    public string Name => _modal == GpsModalNames.Bus ? "GTFSRT_BUS" : "GTFSRT_BRT";
    internal void RequireOperational(string modal)
    {
        if (modal != _modal) throw new InvalidOperationException("GTFS-RT source/modal mismatch.");
        _options.RequireOperational(_modal);
    }

    public GtfsRealtimeGpsSource(string modal, GtfsRealtimeGpsClient client,
        IGtfsRealtimeRouteLookup lookup, GtfsRealtimeGpsOptions options,
        ILogger<GtfsRealtimeGpsSource> logger,
        NoPonto.Application.PhysicalPresence.PhysicalLocationShadow? physicalShadow = null,
        NoPonto.Application.PhysicalPresence.UnifiedLocation? unified = null, PhysicalDiagnostics? diagnostics = null, PhysicalNetworkEvaluation? evaluation = null,
        NoPonto.Application.Health.TransportSourceHealth? health = null)
    { _health = health; _diagnostics = diagnostics; _evaluation = evaluation; _modal = modal; _client = client; _lookup = lookup; _options = options; _logger = logger; _physicalShadow = physicalShadow; _unified = unified; }

    private readonly NoPonto.Application.Health.TransportSourceHealth? _health;
    private bool _readReused;

    public async Task<IReadOnlyList<GpsObservation>> GetPositionsAsync(CancellationToken cancellationToken)
        => (await ReadAsync(cancellationToken)).Observations;

    Task<GpsSourceReadResult> IStatusGpsSource.GetResultAsync(CancellationToken cancellationToken)
        => ReadAsync(cancellationToken);

    // Leitura da sombra da fusao de fontes: mesmo snapshot/cache da fonte
    // operacional, sem registrar saude (a sombra nao mascara a leitura do
    // coletor). O cache do cliente limita o HTTP ao intervalo da fonte.
    internal Task<GpsSourceReadResult> ReadShadowAsync(CancellationToken ct)
        => ReadAsync(ct, registrarSaude: false);

    internal async Task<GpsSourceReadResult> ReadAsync(CancellationToken ct,
        bool registrarSaude = true)
    {
        _options.RequireOperational(_modal);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using var gateBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        gateBudget.CancelAfter(TimeSpan.FromSeconds(_options.GateTimeoutSeconds));
        try { await _readGate.WaitAsync(gateBudget.Token); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("GTFSRT source={source} failure={reason} gate_ms={gateMs:F0}; outra leitura ainda ocupa a fonte.",
                Name, "gate_timeout", watch.Elapsed.TotalMilliseconds);
            if (registrarSaude) RecordHealth(StatusFonteGps.Falha, null, "gate_timeout");
            return new(StatusFonteGps.Falha, [], watch.Elapsed, "gate_timeout");
        }
        try
        {
            _readReused = false;
            return (await ReadCoreAsync(ct, watch.Elapsed.TotalMilliseconds, registrarSaude)) with { Duration = watch.Elapsed, Reused = _readReused };
        }
        finally { _readGate.Release(); }
    }

    private void RecordHealth(StatusFonteGps status, DateTimeOffset? latestDataAt, string? failure)
    {
        if (_modal == GpsModalNames.Bus)
            _health?.Record(NoPonto.Application.Health.TransportFeed.GtfsRt, status, latestDataAt, failure);
    }

    private async Task<GpsSourceReadResult> ReadCoreAsync(CancellationToken ct, double gateMs,
        bool registrarSaude = true)
    {
        var result = await _client.ReadAsync(ct);
        _readReused = result.Acquisition == GtfsHttpAcquisition.LocalCache;
        var now = DateTimeOffset.UtcNow;
        if (_logger.IsEnabled(LogLevel.Information))
        {
            var freshness = PhysicalFreshness(result, now);
            _logger.LogInformation("GTFSRT source={source} acquisition={acquisition} success={success} failure={failure} gate_ms={gateMs:F0} headers_ms={headersMs:F0} body_ms={bodyMs:F0} parse_ms={parseMs:F0} attempts={attempts} bytes={bytes} http_status={httpStatus} acquisition_duration_ms={duration:F0} reused={reused} raw_feed_count={count} body_physical_age_mean_seconds={bodyAge} read_physical_age_mean_seconds={readAge} body_retained_seconds={retained} raw_feed_recent60={recent60}; acquisition is distinct from modal acceptance and SignalR publication.",
                Name, result.Acquisition, result.Success, result.Failure, gateMs + result.Phases.GateMs,
                result.Phases.HeadersMs, result.Phases.BodyMs, result.Phases.ParseMs, result.Phases.Attempts,
                result.Phases.Bytes, result.Phases.HttpStatus, result.Duration.TotalMilliseconds,
                result.Reused, freshness.Count, freshness.BodyAge, freshness.ReadAge,
                result.ReceivedAtUtc is { } received ? (now-received).TotalSeconds : (double?)null,
                freshness.Recent60);
        }
        if (!result.Success)
        {
            if (_modal == GpsModalNames.Bus) _diagnostics?.All("gtfs_acquisition", result.Failure ?? "failed");
            _logger.LogWarning("GTFSRT source={source} failure={reason} last_http_snapshot={last} until={until}; possible historical gap, no catch-up or fallback.",
                Name, result.Failure, _lastHttpSnapshot, now);
            if (registrarSaude && !_readReused) RecordHealth(StatusFonteGps.Falha, null, result.Failure);
            return new(StatusFonteGps.Falha, [], result.Duration, result.Failure);
        }
        if (!result.Reused)
        {
            _logger.LogInformation("GTFSRT source={source} snapshot_previous={previous} snapshot_received={received}; intervening historical coverage unknown, restart starts without coverage.",
                Name, _lastHttpSnapshot, result.ReceivedAtUtc);
            _lastHttpSnapshot = result.ReceivedAtUtc;
        }
        if (ReferenceEquals(result.Snapshot, _mappedSnapshot) && _mappedObservations is not null
            && now < _mappingExpires)
        {
            var stillFresh = _mappedObservations.Where(x => x.GpsTimestamp >= now.AddSeconds(-_options.MaxAgeSeconds)).ToArray();
            if (registrarSaude && !_readReused) RecordHealth(stillFresh.Length == 0 ? StatusFonteGps.Vazio : StatusFonteGps.Sucesso,
                NoPonto.Application.Health.TransportSourceHealth.Latest(stillFresh.Select(x => x.GpsTimestamp)), null);
            return new(stillFresh.Length == 0 ? StatusFonteGps.Vazio : StatusFonteGps.Sucesso,
                stillFresh, result.Duration);
        }
        var raw = result.Snapshot!.Readings.Where(x => x.TimestampGps >= now.AddSeconds(-_options.MaxAgeSeconds)).ToArray();
        if (raw.Length == 0)
        {
            if (registrarSaude && !_readReused) RecordHealth(StatusFonteGps.Vazio, null, null);
            return new(StatusFonteGps.Vazio, [], result.Duration);
        }
        // Orcamento pos-HTTP separado: download lento nao consome o tempo do
        // crosswalk, e crosswalk lento nao estende o tempo de aquisicao.
        using var processingBudget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        processingBudget.CancelAfter(TimeSpan.FromSeconds(_options.ProcessingTimeoutSeconds));
        var processingWatch = System.Diagnostics.Stopwatch.StartNew();
        var crosswalkWatch = System.Diagnostics.Stopwatch.StartNew();
        IReadOnlyList<GtfsRouteMapping> mappings;
        try
        {
            mappings = await _lookup.FindAsync(raw.Select(x => x.RouteId).Distinct(StringComparer.Ordinal).ToArray(), processingBudget.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("GTFSRT source={source} failure={reason} crosswalk_ms={crosswalkMs:F0}; snapshot HTTP nao foi promovido.",
                Name, "crosswalk_timeout", crosswalkWatch.Elapsed.TotalMilliseconds);
            if (registrarSaude && !_readReused) RecordHealth(StatusFonteGps.Falha, null, "crosswalk_timeout");
            return new(StatusFonteGps.Falha, [], result.Duration + processingWatch.Elapsed, "crosswalk_timeout");
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or TimeoutException or IOException)
        {
            _logger.LogWarning("GTFSRT source={source} failure={reason} crosswalk_ms={crosswalkMs:F0}; snapshot HTTP nao foi promovido.",
                Name, "crosswalk_unavailable", crosswalkWatch.Elapsed.TotalMilliseconds);
            if (registrarSaude && !_readReused) RecordHealth(StatusFonteGps.Falha, null, "crosswalk_unavailable");
            return new(StatusFonteGps.Falha, [], result.Duration + processingWatch.Elapsed, "crosswalk_unavailable");
        }
        crosswalkWatch.Stop();
        var routes = mappings.GroupBy(x => x.RouteId, StringComparer.Ordinal)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
        var observations = new List<GpsObservation>();
        if (_modal == GpsModalNames.Bus && _diagnostics is not null)
            foreach (var r in result.Snapshot.Readings.Where(x => _diagnostics.Watches(x.VehicleId)))
                _diagnostics.Record(r.VehicleId, "gtfs_parser_valid", r.TimestampGps, Name, "awaiting_route_direction_speed");
        var unresolved = 0;
        var invalidSpeed = 0;
        var invalidDirection = 0;
        foreach (var r in raw)
        {
            if (!routes.TryGetValue(r.RouteId, out var line) || line.LinhaId == Guid.Empty
                || !line.ModalValidated || line.Brt != (_modal == GpsModalNames.Brt) || string.IsNullOrWhiteSpace(line.Codigo)
                || line.Codigo == "0") { unresolved++; continue; }
            if (r.DirectionId is not null && line.Directions is not null
                && !line.Directions.Contains(r.DirectionId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            { invalidDirection++; continue; }
            var speed = SpeedKmh(r.SpeedRaw, _modal == GpsModalNames.Bus ? _options.BusSpeedUnit : _options.BrtSpeedUnit);
            // Velocidade ausente ou implausivel nao descarta a posicao:
            // ela entra com qualidade menor, velocidade zerada e fora
            // do ETA (SpeedReliable falso).
            if (speed is null) invalidSpeed++;
            var id = r.VehicleId.Trim().ToUpperInvariant();
            if (_modal == GpsModalNames.Brt && !id.StartsWith("BRT-", StringComparison.Ordinal)) id = "BRT-" + id;
            observations.Add(new GpsObservation
            {
                VehicleId = id, Latitude = r.Latitude, Longitude = r.Longitude,
                GpsTimestamp = r.TimestampGps, SpeedKmh = speed ?? 0,
                SpeedReliable = speed is not null,
                Quality = speed is null
                    ? new GpsQuality(SpeedSource: r.SpeedRaw is null
                        ? "ausente" : "implausivel")
                    : null,
                Bearing = r.Bearing,
                ServiceCode = line.Codigo, RouteId = r.RouteId,
                DirectionId = r.DirectionId?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                TripId = r.TripId, Source = Name, Provider = Name,
                Modal = _modal == GpsModalNames.Bus ? "ONIBUS" : "BRT",
                SourceRecordId = r.EntityId, ReceivedAtUtc = result.ReceivedAtUtc ?? now,
            });
        }
        // Canonical aliases can collide after BRT prefixing. Reject those identities instead of choosing arbitrarily.
        var unique = observations.GroupBy(x => x.VehicleId, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1).Select(g => g.Single()).ToArray();
        if (_modal == GpsModalNames.Bus)
        {
            _evaluation?.ObserveGtfs(unique);
            if (_diagnostics is not null) foreach (var r in result.Snapshot.Readings.Where(x => _diagnostics.Watches(x.VehicleId)))
            {
                var reason = r.TimestampGps < now.AddSeconds(-_options.MaxAgeSeconds) ? "expired" :
                    !routes.TryGetValue(r.RouteId, out var line) || line.LinhaId == Guid.Empty || !line.ModalValidated || line.Brt || string.IsNullOrWhiteSpace(line.Codigo) || line.Codigo == "0" ? "route_rejected" :
                    r.DirectionId is not null && line.Directions is not null && !line.Directions.Contains(r.DirectionId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)) ? "direction_rejected" :
                    SpeedKmh(r.SpeedRaw, _options.BusSpeedUnit) is null ? "speed_unreliable_kept" :
                    unique.Any(x => x.VehicleId == r.VehicleId.Trim().ToUpperInvariant()) ? "normalized" : "identity_collision";
                _diagnostics.Record(r.VehicleId, "gtfs_gate", r.TimestampGps, Name, reason);
            }
        }
        if (_unified is { Enabled: true } && _modal == GpsModalNames.Bus)
        {
            try { await _unified.ObserveGtfsAsync(unique, processingBudget.Token); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("GTFSRT source={source} failure={reason} processing_ms={processingMs:F0}; snapshot HTTP nao foi promovido.",
                    Name, "post_processing_timeout", processingWatch.Elapsed.TotalMilliseconds);
                if (registrarSaude && !_readReused) RecordHealth(StatusFonteGps.Falha, null, "post_processing_timeout");
                return new(StatusFonteGps.Falha, [], result.Duration + processingWatch.Elapsed, "post_processing_timeout");
            }
        }
        if (_physicalShadow is { Enabled: true } && _modal == GpsModalNames.Bus)
            foreach (var o in unique.Where(x => x.ServiceCode == "838"))
            {
                var decision = _physicalShadow.Observe(new(new(NoPonto.Application.PhysicalPresence.PhysicalModal.Sppo,
                    NoPonto.Application.PhysicalPresence.PhysicalSource.GtfsRealtime, Name, o.VehicleId),
                    o.GpsTimestamp, o.Latitude, o.Longitude, o.SpeedKmh, o.ServiceCode, o.RouteId,
                    o.TripId, o.SourceRecordId, o.ReceivedAtUtc));
                _logger.LogInformation("Physical selection shadow source=GTFSRT_BUS reason={reason} selected_source={selected_source} uncertain={uncertain}",
                    decision.Reason, decision.Position?.Identity.Source.ToString() ?? "none", decision.Uncertain);
            }
        if (_unified is { Enabled: true } && _unified.IsCohort("843") && _modal == GpsModalNames.Bus)
        {
            foreach (var code in _unified.Cohorts)
            {
                var expected = _unified.RoutesFor(code).ToHashSet(StringComparer.Ordinal);
                var cohortRaw = result.Snapshot.Readings.Where(x => expected.Contains(x.RouteId)).ToArray();
                var cohortFresh = raw.Where(x => expected.Contains(x.RouteId)).ToArray();
                var mapped = cohortFresh.Where(x => routes.TryGetValue(x.RouteId, out var m) && m.Codigo == code
                    && m.LinhaId != Guid.Empty && m.ModalValidated && !m.Brt).ToArray();
                var directed = mapped.Where(x => x.DirectionId is null || routes[x.RouteId].Directions is not { } allowed
                    || allowed.Contains(x.DirectionId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
                _logger.LogInformation("Unified GTFS cohort={cohort} parsed={parsed} within_max_age={age} route_validated={mapped} direction_accepted={direction} speed_accepted={speed} normalized={normalized} normalized_ids={ids} max_age_s={maxAge}",
                    code, cohortRaw.Length, cohortFresh.Length, mapped.Length, directed.Length,
                    directed.Count(x => SpeedKmh(x.SpeedRaw, _options.BusSpeedUnit) is not null),
                    unique.Count(x => x.ServiceCode == code), string.Join(",", unique.Where(x => x.ServiceCode == code).Select(x => x.VehicleId).Take(100)), _options.MaxAgeSeconds);
            }
        }
        _mappedSnapshot = result.Snapshot;
        _mappedObservations = Array.AsReadOnly(unique);
        _mappingExpires = now.AddSeconds(30);
        processingWatch.Stop();
        _logger.LogInformation("GTFSRT source={source} raw={raw} promoted={promoted} unresolved_route={unresolved} invalid_direction={invalidDirection} speed_unreliable_kept={invalidSpeed} parser_rejected={rejected} duplicates={duplicates} reused={reused} crosswalk_ms={crosswalkMs:F0} processing_ms={processingMs:F0}; snapshot does not prove historical coverage.",
            Name, raw.Length, unique.Length, unresolved, invalidDirection, invalidSpeed, result.Snapshot.Rejected,
            result.Snapshot.DuplicateVehicles, result.Reused, crosswalkWatch.Elapsed.TotalMilliseconds,
            processingWatch.Elapsed.TotalMilliseconds);
        // Health so registra sucesso depois do crosswalk e do mapeamento.
        if (registrarSaude && !_readReused) RecordHealth(unique.Length == 0 ? StatusFonteGps.Vazio : StatusFonteGps.Sucesso,
            NoPonto.Application.Health.TransportSourceHealth.Latest(unique.Select(x => x.GpsTimestamp)), null);
        return new(unique.Length == 0 ? StatusFonteGps.Vazio : StatusFonteGps.Sucesso,
            unique, result.Duration + processingWatch.Elapsed);
    }

    // Raw feed aggregates only (before modal/crosswalk filtering). No sorting, IDs or GPS renewal.
    internal static (int Count, double? BodyAge, double? ReadAge, int Recent60) PhysicalFreshness(
        GtfsHttpSnapshot result, DateTimeOffset now)
    {
        if (result.Snapshot is not { Readings.Count: > 0 } snapshot) return (0, null, null, 0);
        double body = 0, current = 0;
        var recent = 0;
        foreach (var row in snapshot.Readings)
        {
            var age = (now-row.TimestampGps).TotalSeconds;
            current += age;
            if (age is >= 0 and <= 60) recent++;
            if (result.ReceivedAtUtc is { } received) body += (received-row.TimestampGps).TotalSeconds;
        }
        return (snapshot.Readings.Count,
            result.ReceivedAtUtc.HasValue ? body/snapshot.Readings.Count : null,
            current/snapshot.Readings.Count, recent);
    }

    internal static double? SpeedKmh(double? raw, GtfsSpeedUnit unit)
    {
        if (raw is null || !double.IsFinite(raw.Value) || raw < 0 || raw >= 999) return null;
        var value = unit switch
        {
            GtfsSpeedUnit.KilometresPerHour => raw.Value,
            GtfsSpeedUnit.MetresPerSecond => raw.Value * 3.6,
            _ => double.NaN,
        };
        return double.IsFinite(value) && value is >= 0 and <= 90 ? value : null;
    }
}
