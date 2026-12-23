using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Caching.Distributed;
using NoPonto.API.Hubs;
using NoPonto.Application.GPS;
using NoPonto.Application.LegacyCompatibility.DTOs;

namespace NoPonto.Application.Barcas;

// Publica as barcas estimadas no mesmo caminho do trem: cache
// ativo/recente + indice da linha e broadcast PosicaoAtualizada para
// quem assinou a linha. Sem isso a barca so existia no REST: o
// SignalR nunca entregava a posicao e o publicador do ciclo GPS,
// sem achar nada no cache da linha assinada, mandava LinhaEsvaziada
// e apagava o snapshot que o cliente tinha carregado.
public sealed class BarcasMapaWorker(
    IServiceScopeFactory scopes,
    IDistributedCache cache,
    IHubContext<GpsHub> hub,
    ILogger<BarcasMapaWorker> logger,
    TimeProvider clock) : BackgroundService
{
    internal const int IntervaloSegundos = 30;
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    // Linhas com barca publicada no ciclo anterior, para limpar o
    // indice e avisar o vazio uma vez quando a operacao acaba, em
    // vez de deixar a ultima posicao apodrecer no cache.
    private readonly HashSet<string> _linhasPublicadas = new(StringComparer.OrdinalIgnoreCase);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("BarcasMapaWorker iniciado — ciclo de {s}s.", IntervaloSegundos);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ProcessarCicloAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Falha no ciclo das barcas no mapa."); }

            try { await Task.Delay(TimeSpan.FromSeconds(IntervaloSegundos), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    internal async Task ProcessarCicloAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var veiculos = scope.ServiceProvider.GetRequiredService<BarcasVeiculosService>();
        var posicoes = await veiculos.ListarAsync(clock.GetUtcNow(), ct: ct);
        await PublicarCicloAsync(posicoes, GpsHub.LinhasComAssinantes, ct);
    }

    internal async Task PublicarCicloAsync(IReadOnlyList<PosicaoVeiculoDto> posicoes,
        IReadOnlyCollection<string> linhasAssinadas, CancellationToken ct)
    {
        var porLinha = posicoes.GroupBy(p => p.CodigoLinha, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        // TTL de tres ciclos: uma falha passageira nao apaga a barca
        // do mapa, mas worker morto nao deixa fantasma por muito tempo.
        var opcoesVeiculo = new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(IntervaloSegundos * 3),
        };
        var opcoesLinha = new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(IntervaloSegundos * 4),
        };

        var escritas = new List<Task>();
        foreach (var pos in posicoes)
        {
            var json = JsonSerializer.Serialize(pos, JsonOpts);
            escritas.Add(cache.SetStringAsync(GpsPollingService.ChaveVeiculoAtivo(pos.Ordem), json, opcoesVeiculo, ct));
            escritas.Add(cache.SetStringAsync(GpsPollingService.ChaveVeiculoRecente(pos.Ordem), json, opcoesVeiculo, ct));
        }
        foreach (var (linha, veiculos) in porLinha)
            escritas.Add(cache.SetStringAsync(GpsPollingService.ChaveLinha(linha),
                string.Join(',', veiculos.Select(p => p.Ordem).Distinct(StringComparer.OrdinalIgnoreCase)),
                opcoesLinha, ct));

        var esvaziadas = _linhasPublicadas.Where(l => !porLinha.ContainsKey(l)).ToArray();
        foreach (var linha in esvaziadas)
            escritas.Add(cache.RemoveAsync(GpsPollingService.ChaveLinha(linha), ct));
        await Task.WhenAll(escritas);

        var broadcasts = new List<Task>();
        foreach (var linha in linhasAssinadas)
        {
            if (porLinha.TryGetValue(linha, out var veiculos))
                broadcasts.Add(hub.Clients.Group(GpsHub.GrupoLinha(linha)).SendAsync("PosicaoAtualizada",
                    veiculos.Select(FrontendLegacyPosicaoSignalRDto.From).ToArray(), ct));
            else if (esvaziadas.Contains(linha, StringComparer.OrdinalIgnoreCase))
                broadcasts.Add(hub.Clients.Group(GpsHub.GrupoLinha(linha)).SendAsync("LinhaEsvaziada",
                    new { CodigoLinha = linha }, ct));
        }
        if (broadcasts.Count > 0) await Task.WhenAll(broadcasts);

        _linhasPublicadas.Clear();
        foreach (var linha in porLinha.Keys) _linhasPublicadas.Add(linha);
        logger.LogDebug("Barcas no mapa: {n} posicoes estimadas em {l} linhas.",
            posicoes.Count, porLinha.Count);
    }
}
