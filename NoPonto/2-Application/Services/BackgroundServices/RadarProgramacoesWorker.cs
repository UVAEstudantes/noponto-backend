using Microsoft.Extensions.Options;
using NoPonto.Application.Radar;

namespace NoPonto.Application.Services.BackgroundServices;

public sealed class RadarProgramacoesWorker(IServiceScopeFactory scopes, IOptions<RadarOptions> options,
    TimeProvider clock, ILogger<RadarProgramacoesWorker> logger) : BackgroundService
{
    private DateTimeOffset ultimaLimpeza = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled || !options.Value.WorkerEnabled) return;
        await Task.Yield();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var executor = scope.ServiceProvider.GetRequiredService<RadarProgramacoesExecutor>();
                    // Vencidas primeiro: aviso previo esperando rate limit
                    // nao pode atrasar a ativacao da ocorrencia.
                    var due = await executor.VencidasAsync(stoppingToken);
                    foreach (var p in due)
                    {
                        try
                        {
                            await using var execution = scopes.CreateAsyncScope();
                            await execution.ServiceProvider.GetRequiredService<RadarProgramacoesExecutor>()
                                .ExecutarAsync(p.InstalacaoId, p.Id, stoppingToken);
                        }
                        catch (Exception) when (!stoppingToken.IsCancellationRequested)
                        { logger.LogWarning("Radar programação indisponível; nova tentativa no próximo ciclo."); }
                    }
                    // Retencao das execucoes (90 dias), em lote e no
                    // maximo a cada 6 horas neste processo.
                    if (clock.GetUtcNow() - ultimaLimpeza >= TimeSpan.FromHours(6))
                    {
                        ultimaLimpeza = clock.GetUtcNow();
                        try
                        {
                            await using var limpeza = scopes.CreateAsyncScope();
                            await limpeza.ServiceProvider.GetRequiredService<RadarProgramacoesExecutor>()
                                .LimparExecucoesAntigasAsync(stoppingToken);
                        }
                        catch (Exception) when (!stoppingToken.IsCancellationRequested)
                        { logger.LogWarning("Radar programações: limpeza de execuções indisponível."); }
                    }
                    // Aviso previo de 30 minutos, no mesmo ciclo das vencidas.
                    foreach (var p in await executor.ParaAvisarAsync(stoppingToken))
                    {
                        try
                        {
                            await using var aviso = scopes.CreateAsyncScope();
                            await aviso.ServiceProvider.GetRequiredService<RadarProgramacoesExecutor>()
                                .AvisarAsync(p.InstalacaoId, p.Id, stoppingToken);
                        }
                        catch (Exception) when (!stoppingToken.IsCancellationRequested)
                        { logger.LogWarning("Radar aviso previo indisponível; nova tentativa no próximo ciclo."); }
                    }
                }
                catch (Exception) when (!stoppingToken.IsCancellationRequested)
                { logger.LogWarning("Radar programações: ciclo indisponível."); }
                await Task.Delay(TimeSpan.FromSeconds(options.Value.IntervalSeconds), clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
