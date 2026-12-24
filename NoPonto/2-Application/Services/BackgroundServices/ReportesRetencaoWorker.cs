using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoPonto.Application.Reportes;

namespace NoPonto.Application.Services.BackgroundServices;

// Expurgo diario do diagnostico antigo dos reportes. Primeira rodada
// alguns minutos depois da subida, para nao competir com o deploy, e
// depois uma vez por dia: e um UPDATE pequeno, sem varredura pesada.
public sealed class ReportesRetencaoWorker(
    IServiceScopeFactory escopos,
    TimeProvider clock,
    ILogger<ReportesRetencaoWorker> logger) : BackgroundService
{
    internal static readonly TimeSpan AtrasoInicial = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan Intervalo = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(AtrasoInicial, clock, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var escopo = escopos.CreateScope();
                var reportes = escopo.ServiceProvider
                    .GetRequiredService<ReportesService>();
                var expurgados = await reportes
                    .ExpurgarDiagnosticoAntigoAsync(stoppingToken);
                if (expurgados > 0)
                    logger.LogInformation(
                        "Retencao de reportes: diagnostico expurgado de {Total} reportes antigos.",
                        expurgados);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(
                    "Retencao de reportes falhou: {Categoria}.",
                    ex.GetType().Name);
            }
            try
            {
                await Task.Delay(Intervalo, clock, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
