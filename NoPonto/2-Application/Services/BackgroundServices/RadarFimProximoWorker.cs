using Microsoft.Extensions.Options;
using NoPonto.Application.Radar;

namespace NoPonto.Application.Services.BackgroundServices;

// Varre as sessoes ativas a cada ciclo e avisa as que terminam em ate
// 10 min, uma vez por fim vigente.
public sealed class RadarFimProximoWorker(IServiceScopeFactory scopes,
    IOptions<RadarOptions> options, TimeProvider clock,
    ILogger<RadarFimProximoWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled || !options.Value.WorkerEnabled
            || !options.Value.PushEnabled) return;
        await Task.Yield();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider
                        .GetRequiredService<RadarFimProximoService>()
                        .AvisarAsync(stoppingToken);
                }
                catch (Exception) when (!stoppingToken.IsCancellationRequested)
                { logger.LogWarning("Radar aviso de fim indisponível; nova tentativa no próximo ciclo."); }
                await Task.Delay(TimeSpan.FromSeconds(options.Value.IntervalSeconds),
                    clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
