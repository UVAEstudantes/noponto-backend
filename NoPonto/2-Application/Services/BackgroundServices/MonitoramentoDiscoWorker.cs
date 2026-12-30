using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace NoPonto.Application.Services.BackgroundServices;

public sealed class MonitoramentoDiscoOptions
{
    public const string Section = "MonitoramentoDisco";
    public bool Enabled { get; set; } = true;
    public int IntervalMinutes { get; set; } = 5;
    public string Path { get; set; } = "/";
    public double DiskWarningPercent { get; set; } = 80;
    public double DiskCriticalPercent { get; set; } = 90;
    public double GrowthWarningGbPerDay { get; set; } = 2;
    public double DaysToFullWarning { get; set; } = 7;
    public double IoPressureWarningPercent { get; set; } = 50;
    public int AlertCooldownMinutes { get; set; } = 60;
    // Maiores tabelas do banco na foto. Tabela fora das conhecidas
    // (outbox/historico, ja vigiadas) acima do limiar ou crescendo
    // rapido alerta: e assim que uma tabela sem retencao aparece
    // antes de virar emergencia.
    public int TopTablesCount { get; set; } = 10;
    public double TableWarningGb { get; set; } = 2;
    public double TableGrowthWarningGbPerDay { get; set; } = 1;

    public bool Valid() => IntervalMinutes is > 0 and <= 1440
        && !string.IsNullOrWhiteSpace(Path)
        && DiskWarningPercent is > 0 and < 100
        && DiskCriticalPercent > DiskWarningPercent && DiskCriticalPercent <= 100
        && GrowthWarningGbPerDay > 0
        && DaysToFullWarning > 0
        && IoPressureWarningPercent is > 0 and <= 100
        && AlertCooldownMinutes is >= 0 and <= 1440
        && TopTablesCount is > 0 and <= 50
        && TableWarningGb > 0
        && TableGrowthWarningGbPerDay > 0;
}

public sealed record MonitoramentoTabelaSnapshot(
    string Nome,
    double TamanhoGb,
    double? CrescimentoGbPorDia);

public sealed record MonitoramentoDiscoSnapshot(
    DateTimeOffset GeradoEmUtc,
    double DiscoTotalGb,
    double DiscoLivreGb,
    double DiscoUsadoPercentual,
    double? CrescimentoGbPorDia,
    double? DiasAteEncher,
    double? PressaoIoPercentual,
    double? BancoGb,
    IReadOnlyDictionary<string, double> TabelasGb,
    IReadOnlyList<string> Alertas,
    IReadOnlyList<MonitoramentoTabelaSnapshot>? MaioresTabelas = null);

public sealed class MonitoramentoDiscoState
{
    private MonitoramentoDiscoSnapshot? _latest;
    public MonitoramentoDiscoSnapshot? Latest => Volatile.Read(ref _latest);
    internal void Record(MonitoramentoDiscoSnapshot snapshot) =>
        Volatile.Write(ref _latest, snapshot);
}

internal static class MonitoramentoDiscoPolicy
{
    internal static (double? GrowthGbPerDay, double? DaysToFull) Growth(
        MonitoramentoDiscoSnapshot? previous, DateTimeOffset now, double freeGb)
    {
        if (previous is null) return (null, null);
        var days = (now - previous.GeradoEmUtc).TotalDays;
        if (days <= 0) return (null, null);
        var growth = (previous.DiscoLivreGb - freeGb) / days;
        double? daysToFull = growth > 0 ? freeGb / growth : null;
        return (growth, daysToFull);
    }

    internal static IReadOnlyList<string> Alerts(
        MonitoramentoDiscoOptions options, double usedPercent, double freeGb,
        double? growthGbPerDay, double? daysToFull, double? ioPressurePercent)
    {
        var alerts = new List<string>();
        if (usedPercent >= options.DiskCriticalPercent)
            alerts.Add($"disco_critico:{usedPercent:F1}% usado, {freeGb:F1} GB livres");
        else if (usedPercent >= options.DiskWarningPercent)
            alerts.Add($"disco_alto:{usedPercent:F1}% usado, {freeGb:F1} GB livres");
        if (growthGbPerDay is { } growth && growth >= options.GrowthWarningGbPerDay)
            alerts.Add($"crescimento_alto:{growth:F2} GB/dia");
        if (daysToFull is { } days && days <= options.DaysToFullWarning)
            alerts.Add($"disco_enchendo:{days:F1} dias ate encher no ritmo atual");
        if (ioPressurePercent is { } io && io >= options.IoPressureWarningPercent)
            alerts.Add($"pressao_io_alta:{io:F1}% (some avg60)");
        return alerts;
    }

    internal static readonly string[] TabelasConhecidas =
        ["OutboxViagens", "HistoricoPassagens"];

    // Acrescenta crescimento por tabela comparando com a foto anterior.
    internal static IReadOnlyList<MonitoramentoTabelaSnapshot> TableGrowth(
        IReadOnlyList<MonitoramentoTabelaSnapshot> tables,
        MonitoramentoDiscoSnapshot? previous, DateTimeOffset now)
    {
        if (previous?.MaioresTabelas is not { Count: > 0 }) return tables;
        var days = (now - previous.GeradoEmUtc).TotalDays;
        if (days <= 0) return tables;
        var before = previous.MaioresTabelas.ToDictionary(x => x.Nome, x => x.TamanhoGb);
        return tables.Select(table => before.TryGetValue(table.Nome, out var old)
            ? table with { CrescimentoGbPorDia = (table.TamanhoGb - old) / days }
            : table).ToList();
    }

    internal static IReadOnlyList<string> TableAlerts(
        MonitoramentoDiscoOptions options,
        IReadOnlyList<MonitoramentoTabelaSnapshot> tables)
    {
        var alerts = new List<string>();
        foreach (var table in tables)
        {
            if (TabelasConhecidas.Contains(table.Nome)) continue;
            if (table.TamanhoGb >= options.TableWarningGb)
                alerts.Add(
                    $"tabela_grande:{table.Nome}={table.TamanhoGb:F2}GB " +
                    $"(limiar {options.TableWarningGb:F1}GB, fora das tabelas conhecidas)");
            if (table.CrescimentoGbPorDia is { } growth
                && growth >= options.TableGrowthWarningGbPerDay)
                alerts.Add(
                    $"tabela_crescendo:{table.Nome}={table.TamanhoGb:F2}GB " +
                    $"crescendo {growth:F2} GB/dia");
        }
        return alerts;
    }

    internal static double? ParseIoPressureSomeAvg60(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        foreach (var line in content.Split('\n'))
        {
            if (!line.StartsWith("some ", StringComparison.Ordinal)) continue;
            foreach (var field in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!field.StartsWith("avg60=", StringComparison.Ordinal)) continue;
                return double.TryParse(field[6..], NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var value) ? value : null;
            }
        }
        return null;
    }
}

/// <summary>
/// Foto periodica de disco, crescimento, pressao de I/O e tabelas grandes,
/// com alerta em log (com cooldown) e snapshot para o painel admin.
/// Leitura barata e fail-open: falha de leitura nunca derruba a API.
/// </summary>
public sealed class MonitoramentoDiscoWorker(
    NpgsqlDataSource source, MonitoramentoDiscoOptions options,
    MonitoramentoDiscoState state, ILogger<MonitoramentoDiscoWorker> logger)
    : BackgroundService
{
    private readonly Dictionary<string, DateTimeOffset> _lastAlertUtc = new();

    internal Func<DateTimeOffset> UtcNow { get; init; } = () => DateTimeOffset.UtcNow;
    internal Func<(double TotalGb, double FreeGb)>? DiskOverride { get; init; }
    internal Func<double?>? IoPressureOverride { get; init; }
    internal Func<CancellationToken, Task<(double? BancoGb, IReadOnlyList<MonitoramentoTabelaSnapshot> Tabelas)>>?
        DatabaseOverride { get; init; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled || !options.Valid())
        {
            logger.LogWarning("Monitoramento de disco desligado ou com configuracao invalida.");
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Monitoramento de disco falhou; proxima foto no proximo ciclo.");
            }
            try { await Task.Delay(TimeSpan.FromMinutes(options.IntervalMinutes), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    internal async Task<MonitoramentoDiscoSnapshot> RunOnceAsync(CancellationToken ct)
    {
        var now = UtcNow();
        var (totalGb, freeGb) = DiskOverride?.Invoke() ?? ReadDisk();
        var usedPercent = totalGb > 0 ? (totalGb - freeGb) / totalGb * 100 : 0;
        var ioPressure = IoPressureOverride?.Invoke() ?? ReadIoPressure();
        var (bancoGb, tabelas) = DatabaseOverride is not null
            ? await DatabaseOverride(ct)
            : await ReadDatabaseAsync(ct);
        tabelas = MonitoramentoDiscoPolicy.TableGrowth(tabelas, state.Latest, now);
        var (growth, daysToFull) = MonitoramentoDiscoPolicy.Growth(state.Latest, now, freeGb);
        var alerts = MonitoramentoDiscoPolicy.Alerts(
                options, usedPercent, freeGb, growth, daysToFull, ioPressure)
            .Concat(MonitoramentoDiscoPolicy.TableAlerts(options, tabelas))
            .ToList();
        var tabelasGb = tabelas.ToDictionary(x => x.Nome, x => x.TamanhoGb);
        var snapshot = new MonitoramentoDiscoSnapshot(
            now, totalGb, freeGb, usedPercent, growth, daysToFull, ioPressure,
            bancoGb, tabelasGb, alerts, tabelas);
        state.Record(snapshot);
        LogAlerts(snapshot);
        return snapshot;
    }

    private void LogAlerts(MonitoramentoDiscoSnapshot snapshot)
    {
        foreach (var alert in snapshot.Alertas)
        {
            // Alerta de tabela tem cooldown por tabela, nao um para todas.
            var parts = alert.Split(':');
            var key = parts[0].StartsWith("tabela_", StringComparison.Ordinal)
                && parts.Length > 1
                ? $"{parts[0]}:{parts[1].Split('=')[0]}"
                : parts[0];
            if (_lastAlertUtc.TryGetValue(key, out var last)
                && snapshot.GeradoEmUtc - last < TimeSpan.FromMinutes(options.AlertCooldownMinutes))
                continue;
            _lastAlertUtc[key] = snapshot.GeradoEmUtc;
            var critical = key is "disco_critico" or "disco_enchendo";
            if (critical)
                logger.LogError(
                    "ALERTA DISCO {Alerta} banco_gb={BancoGb} tabelas={Tabelas}",
                    alert, snapshot.BancoGb, FormatTables(snapshot.TabelasGb));
            else
                logger.LogWarning(
                    "ALERTA DISCO {Alerta} banco_gb={BancoGb} tabelas={Tabelas}",
                    alert, snapshot.BancoGb, FormatTables(snapshot.TabelasGb));
        }
        if (snapshot.Alertas.Count == 0 && _lastAlertUtc.Count > 0)
        {
            _lastAlertUtc.Clear();
            logger.LogInformation(
                "Monitoramento de disco normalizado: {Usado:F1}% usado, {Livre:F1} GB livres.",
                snapshot.DiscoUsadoPercentual, snapshot.DiscoLivreGb);
        }
    }

    private static string FormatTables(IReadOnlyDictionary<string, double> tables) =>
        string.Join(", ", tables.Select(x => $"{x.Key}={x.Value:F2}GB"));

    private (double TotalGb, double FreeGb) ReadDisk()
    {
        var drive = new DriveInfo(options.Path);
        return (drive.TotalSize / 1073741824.0, drive.AvailableFreeSpace / 1073741824.0);
    }

    private static double? ReadIoPressure()
    {
        try
        {
            return MonitoramentoDiscoPolicy.ParseIoPressureSomeAvg60(
                File.ReadAllText("/proc/pressure/io"));
        }
        catch { return null; }
    }

    private async Task<(double?, IReadOnlyList<MonitoramentoTabelaSnapshot>)> ReadDatabaseAsync(
        CancellationToken ct)
    {
        try
        {
            // So metadado (pg_stat_user_tables + pg_total_relation_size),
            // sem varrer dado. Top-N mais as conhecidas, mesmo fora do top.
            await using var command = source.CreateCommand("""
                WITH tamanhos AS (
                    SELECT relname, pg_total_relation_size(relid) AS bytes
                    FROM pg_stat_user_tables
                    WHERE schemaname='public'
                ), maiores AS (
                    SELECT relname, bytes FROM tamanhos
                    ORDER BY bytes DESC LIMIT @top
                )
                SELECT pg_database_size(current_database()), relname, bytes
                FROM (
                    SELECT * FROM maiores
                    UNION
                    SELECT relname, bytes FROM tamanhos
                    WHERE relname=ANY(@conhecidas)
                ) foto
                ORDER BY bytes DESC
                """);
            command.CommandTimeout = 10;
            command.Parameters.AddWithValue("top", options.TopTablesCount);
            command.Parameters.AddWithValue(
                "conhecidas", MonitoramentoDiscoPolicy.TabelasConhecidas);
            double? bancoGb = null;
            var tables = new List<MonitoramentoTabelaSnapshot>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                bancoGb = reader.GetInt64(0) / 1073741824.0;
                tables.Add(new MonitoramentoTabelaSnapshot(
                    reader.GetString(1), reader.GetInt64(2) / 1073741824.0, null));
            }
            return (bancoGb, tables);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Monitoramento de disco nao leu tamanhos do banco.");
            return (null, []);
        }
    }
}
