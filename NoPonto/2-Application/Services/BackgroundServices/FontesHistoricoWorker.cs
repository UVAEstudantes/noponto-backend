using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoPonto.Application.Health;

namespace NoPonto.Application.Services.BackgroundServices;

// Amostra a saude das fontes a cada 60s para o historico do painel.
// Primeira amostra imediata, para a tela nao abrir vazia apos o deploy.
public sealed class FontesHistoricoWorker(
    FontesHistoricoService historico, TimeProvider clock,
    ILogger<FontesHistoricoWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                historico.Coletar();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(
                    "Historico de fontes falhou ao amostrar: {Categoria}.",
                    ex.GetType().Name);
            }
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(60), clock, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
