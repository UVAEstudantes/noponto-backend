using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoPonto.Application.GPS;
using NoPonto.Data.Repositories;

namespace NoPonto.Application.Services.BackgroundServices;

// Flush de 1 minuto dos agregados de continuidade/ITS shadow. So le o
// estado que as coletas ja mantem em memoria (a leitura tambem expira
// episodio/ponte vencidos, o que mantem os contadores honestos mesmo sem
// ninguem abrir o painel) e grava no maximo 2 linhas por flush. Falha de
// gravacao nao perde delta nem derruba nada: a base so avanca depois do
// commit e o proximo flush tenta de novo com o delta acumulado.
public sealed class ColetaAgregadosWorker(ColetaAgregadosService agregados,
    MemoriaVeiculoShadowService memoriaVeiculo,
    ItsDirecionadaShadowService itsDirecionada,
    FusaoFontesShadowService fusaoFontes,
    ColetaAgregadosRepository repository,
    ILogger<ColetaAgregadosWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(agregados.Options.FlushSegundos),
                    stoppingToken);
                if (!agregados.Ativo) continue;
                var agora = DateTimeOffset.UtcNow;
                var lote = agregados.Preparar(agora,
                    memoriaVeiculo.Estado(agora), itsDirecionada.Estado(agora),
                    fusaoFontes.Estado());
                await repository.GravarAsync(lote.Deltas,
                    agora.AddDays(-agregados.Options.RetencaoDias),
                    stoppingToken);
                agregados.Confirmar(lote, agora);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                agregados.RegistrarErro(DateTimeOffset.UtcNow, ex.GetType().Name);
                logger.LogWarning(ex,
                    "Coleta agregados flush falhou; delta fica para o proximo.");
            }
        }
    }
}
