using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoPonto.Application.GPS;
using NoPonto.Data.Repositories;

namespace NoPonto.Application.Services.BackgroundServices;

// Flush em lote dos agregados do shadow, expiracao de pendentes e teto de
// disco. Desligado por padrao; ligado, acorda uma vez por minuto.
public sealed class EtaShadowWorker(EtaShadowService shadow, EtaShadowRepository repository,
    ILogger<EtaShadowWorker> logger) : BackgroundService
{
    private DateTimeOffset _proximoResumo = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(shadow.Options.FlushSegundos), stoppingToken);
                if (!shadow.Options.Enabled) continue;
                shadow.Expirar(DateTimeOffset.UtcNow);
                var celulas = shadow.Drenar();
                if (celulas.Count > 0)
                    await repository.GravarAsync(celulas, stoppingToken);
                var serie = shadow.DrenarSerie();
                if (serie.Count > 0)
                    await repository.GravarSerieAsync(serie, stoppingToken);
                await repository.PodarSerieAsync(shadow.Options.SerieRetencaoDias, stoppingToken);
                var tamanho = await repository.TamanhoBytesAsync(stoppingToken);
                shadow.RegistrarFlush(DateTimeOffset.UtcNow, celulas.Count, tamanho);
                if (tamanho > (long)shadow.Options.OrcamentoMb * 1024 * 1024
                    && !shadow.ParadoPorTeto)
                {
                    shadow.PararPorTeto();
                    logger.LogWarning(
                        "EtaShadow parado por teto: tamanho_bytes={Tamanho} orcamento_mb={Orcamento}",
                        tamanho, shadow.Options.OrcamentoMb);
                }
                if (DateTimeOffset.UtcNow >= _proximoResumo)
                {
                    _proximoResumo = DateTimeOffset.UtcNow.AddHours(1);
                    logger.LogInformation(
                        "EtaShadow: ativo={Ativo} pendentes={Pendentes} descartes_overflow={Descartes} tamanho_bytes={Tamanho} parado_por_teto={Parado}",
                        shadow.Ativo, shadow.Pendentes, shadow.DescartesOverflow,
                        tamanho, shadow.ParadoPorTeto);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                // Falha do shadow degrada a coleta, nunca o app.
                shadow.RegistrarErroFlush(DateTimeOffset.UtcNow, ex.GetType().Name);
                logger.LogWarning(ex, "EtaShadow flush falhou; coleta segue no proximo ciclo.");
            }
        }
    }
}
