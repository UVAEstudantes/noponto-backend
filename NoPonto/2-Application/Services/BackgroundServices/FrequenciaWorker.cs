using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoPonto.Application.GPS;
using NoPonto.Data.Repositories;

namespace NoPonto.Application.Services.BackgroundServices;

// Flush em lote dos agregados de frequencia e teto de disco. A coleta
// comeca ligada (Frequencia:Enabled); desligada, o worker so acorda e
// volta a dormir, sem tocar no banco.
public sealed class FrequenciaWorker(FrequenciaService frequencia,
    FrequenciaRepository repository, ILogger<FrequenciaWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(frequencia.Options.FlushSegundos),
                    stoppingToken);
                if (!frequencia.Options.Enabled) continue;
                var deltas = frequencia.DrenarDeltas();
                if (deltas.Count > 0)
                    await repository.GravarAsync(deltas, stoppingToken);
                var tamanho = await repository.TamanhoBytesAsync(stoppingToken);
                frequencia.RegistrarFlush(DateTimeOffset.UtcNow, tamanho);
                if (tamanho > (long)frequencia.Options.OrcamentoMb * 1024 * 1024
                    && !frequencia.ParadoPorTeto)
                {
                    frequencia.PararPorTeto();
                    logger.LogWarning(
                        "Frequencia parada por teto: tamanho_bytes={Tamanho} orcamento_mb={Orcamento}",
                        tamanho, frequencia.Options.OrcamentoMb);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                // Falha do flush degrada a coleta, nunca o app. Os deltas
                // drenados neste ciclo se perdem; o proximo recomeca do
                // que for observado dali em diante.
                frequencia.RegistrarErroFlush(DateTimeOffset.UtcNow,
                    ex.GetType().Name);
                logger.LogWarning(ex,
                    "Frequencia flush falhou; coleta segue no proximo ciclo.");
            }
        }
    }
}
