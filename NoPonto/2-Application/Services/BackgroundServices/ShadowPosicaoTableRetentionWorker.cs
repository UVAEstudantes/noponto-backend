using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoPonto.Application.GPS;
using Npgsql;

namespace NoPonto.Application.Services.BackgroundServices;

/// <summary>
/// Retencao da tabela do shadow de posicao, que nao tinha nenhuma.
/// Nasce desligada (TableRetentionEnabled=false): ligar so fora de pico,
/// porque cada lote gera WAL no mesmo disco que a emergencia tenta aliviar.
/// Lotes pequenos com pausa e teto por execucao; nunca delete unico.
/// </summary>
public sealed class ShadowPosicaoTableRetentionWorker(
    NpgsqlDataSource source, PositionCorrectionShadowPipelineOptions options,
    ILogger<ShadowPosicaoTableRetentionWorker> logger) : BackgroundService
{
    internal Func<DateTimeOffset> UtcNow { get; init; } = () => DateTimeOffset.UtcNow;
    internal Func<DateTimeOffset, int, CancellationToken, Task<int>>? DeleteBatchOverride { get; init; }
    internal Func<TimeSpan, CancellationToken, Task>? DelayOverride { get; init; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(
            TimeSpan.FromMinutes(Math.Max(1, options.TableRetentionIntervalMinutes)));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken)) break;
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Retencao da tabela do shadow de posicao falhou; nada foi apagado alem dos lotes concluidos.");
            }
        }
    }

    internal async Task<int> RunOnceAsync(CancellationToken ct)
    {
        if (!options.TableRetentionEnabled || !options.Valid()) return 0;
        var cutoff = UtcNow().AddDays(-options.TableRetentionDays);
        var deleted = 0;
        for (var batch = 0; batch < options.TableRetentionMaxBatchesPerRun; batch++)
        {
            ct.ThrowIfCancellationRequested();
            var count = await (DeleteBatchOverride ?? DeleteBatchAsync)(
                cutoff, options.TableRetentionBatchSize, ct);
            deleted += count;
            if (count < options.TableRetentionBatchSize) break;
            if (batch + 1 < options.TableRetentionMaxBatchesPerRun
                && options.TableRetentionDelayBetweenBatchesMs > 0)
                await (DelayOverride ?? ((delay, token) => Task.Delay(delay, token)))(
                    TimeSpan.FromMilliseconds(options.TableRetentionDelayBetweenBatchesMs), ct);
        }
        if (deleted > 0)
            logger.LogInformation(
                "Retencao shadow posicao: apagadas={Deleted} corte_utc={CutoffUtc} retencao_dias={Days}",
                deleted, cutoff, options.TableRetentionDays);
        return deleted;
    }

    private async Task<int> DeleteBatchAsync(DateTimeOffset cutoff, int batchSize, CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            WITH antigos AS (
                SELECT ctid FROM "PositionCorrectionShadowOrigins"
                WHERE "PersistidoEmUtc" < @cutoff
                ORDER BY "PersistidoEmUtc"
                LIMIT @limite
            )
            DELETE FROM "PositionCorrectionShadowOrigins" o USING antigos a WHERE o.ctid=a.ctid
            """);
        command.CommandTimeout = 60;
        command.Parameters.AddWithValue("cutoff", cutoff);
        command.Parameters.AddWithValue("limite", batchSize);
        return await command.ExecuteNonQueryAsync(ct);
    }
}
