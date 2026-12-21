using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoPonto.Application.AdminEstrutura;

namespace NoPonto.Application.Services.BackgroundServices;

// Expira ativacoes em teste de versao de padrao vencidas sem
// confirmacao, voltando cada padrao para a versao anterior. A
// varredura e barata: so linhas em teste vencidas, pelo indice
// parcial em TesteExpiraEmUtc. Primeira passada imediata para teste
// que venceu com a API fora do ar reverter na subida; depois, a
// cada 30 segundos. As leituras do painel tambem expiram de forma
// preguicosa, entao o worker e a garantia sem ninguem na tela.
public sealed class TestePadraoExpiracaoWorker(
    IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<TestePadraoExpiracaoWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var service = scope.ServiceProvider
                    .GetRequiredService<AdminEstruturaService>();
                var expirados = await service.ExpirarTestesVencidosAsync(
                    clock.GetUtcNow(), ct: stoppingToken);
                if (expirados > 0)
                    logger.LogInformation(
                        "Ativacoes em teste expiradas: {Quantidade}.", expirados);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(
                    "Expiracao de testes de padrao falhou: {Categoria}.",
                    ex.GetType().Name);
            }
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), clock, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
