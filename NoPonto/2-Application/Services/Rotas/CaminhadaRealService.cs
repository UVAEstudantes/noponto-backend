using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace NoPonto.Application.Rotas;

// Caminhada real pelas ruas via OSRM foot local (grafo da regiao
// metropolitana construido fora do servidor). So refina os trechos
// a pe das opcoes finalistas do pool de rotas: origem ate o
// embarque, troca entre paradas e desembarque ate o destino, em
// lote pelo servico /table. Candidato continua filtrado pela
// linha reta com fator de correcao; sem OSRM no ar, com timeout
// ou sem rota entre os pontos, o trecho fica na reta rotulada
// como estimativa e a busca nao quebra.
//
// Configuracao por ambiente, sem segredo:
//   Osrm__Habilitado=true|false (padrao true)
//   Osrm__BaseUrl=http://host.docker.internal:5001 (padrao)
// O container da API precisa alcancar o OSRM: host.docker.internal
// exige extra_hosts host-gateway no compose, ou aponte BaseUrl
// para o container do OSRM na mesma rede (ex.: http://osrm:5000).
// Falha entra em cooldown de 60 s para nao pagar timeout em toda
// busca enquanto o OSRM estiver fora.
public sealed class CaminhadaRealService(
    IHttpClientFactory httpFactory, IConfiguration configuracao)
{
    internal const string NomeClienteHttp = "osrm-caminhada";
    // Teto de coordenadas por chamada /table (o servidor roda com
    // --max-table-size 200; ficar abaixo deixa folga).
    internal const int MaximoCoordenadasPorChamada = 90;
    private static readonly TimeSpan OrcamentoTotal =
        TimeSpan.FromMilliseconds(2500);
    private static readonly TimeSpan CooldownFalha =
        TimeSpan.FromSeconds(60);
    private static readonly TimeSpan CacheValidade =
        TimeSpan.FromHours(24);
    private const int CacheTeto = 4096;

    // Trecho a pe refinado: distancia e tempo pelas ruas. Real
    // false e a reta com fator de correcao, rotulada estimativa.
    internal sealed record TrechoCaminhada(
        double DistanciaMetros, double TempoMinutos, bool Real);

    private static readonly ConcurrentDictionary<string,
        (DateTimeOffset Expira, TrechoCaminhada? Trecho)> Cache = new();
    private static DateTimeOffset _cooldownAte = DateTimeOffset.MinValue;

    public bool Habilitado =>
        !bool.TryParse(configuracao["Osrm:Habilitado"], out var ligado)
        || ligado;

    private string BaseUrl =>
        (configuracao["Osrm:BaseUrl"] is { Length: > 0 } url
            ? url : "http://host.docker.internal:5001").TrimEnd('/');

    // Matriz de trechos a pe de cada origem para cada destino,
    // na mesma ordem das listas. Posicao null e trecho sem
    // resposta do OSRM (sem rota, falha ou desligado): quem
    // chama mantem a reta daquele trecho.
    internal async Task<TrechoCaminhada?[,]> MatrizAsync(
        IReadOnlyList<(double Latitude, double Longitude)> origens,
        IReadOnlyList<(double Latitude, double Longitude)> destinos,
        CancellationToken ct)
    {
        var resultado = new TrechoCaminhada?[origens.Count, destinos.Count];
        if (!Habilitado || origens.Count == 0 || destinos.Count == 0)
            return resultado;

        var faltando = new List<(int I, int J)>();
        for (var i = 0; i < origens.Count; i++)
        for (var j = 0; j < destinos.Count; j++)
        {
            if (Cache.TryGetValue(Chave(origens[i], destinos[j]),
                    out var emCache)
                && emCache.Expira > DateTimeOffset.UtcNow)
                resultado[i, j] = emCache.Trecho;
            else
                faltando.Add((i, j));
        }
        if (faltando.Count == 0
            || DateTimeOffset.UtcNow < _cooldownAte)
            return resultado;

        using var orcamento = CancellationTokenSource
            .CreateLinkedTokenSource(ct);
        orcamento.CancelAfter(OrcamentoTotal);
        try
        {
            // Blocos de linhas e colunas cabendo no teto de
            // coordenadas por chamada.
            var linhasPorBloco = Math.Max(1,
                MaximoCoordenadasPorChamada / 2);
            for (var i0 = 0; i0 < origens.Count; i0 += linhasPorBloco)
            {
                var linhas = Math.Min(linhasPorBloco,
                    origens.Count - i0);
                var colunasPorBloco = Math.Max(1,
                    MaximoCoordenadasPorChamada - linhas);
                for (var j0 = 0; j0 < destinos.Count;
                     j0 += colunasPorBloco)
                {
                    var colunas = Math.Min(colunasPorBloco,
                        destinos.Count - j0);
                    if (!faltando.Any(x => x.I >= i0
                            && x.I < i0 + linhas
                            && x.J >= j0 && x.J < j0 + colunas))
                        continue;
                    var bloco = await ChamarTableAsync(
                        origens.Skip(i0).Take(linhas).ToArray(),
                        destinos.Skip(j0).Take(colunas).ToArray(),
                        orcamento.Token);
                    for (var i = 0; i < linhas; i++)
                    for (var j = 0; j < colunas; j++)
                    {
                        resultado[i0 + i, j0 + j] = bloco[i, j];
                        GuardarCache(origens[i0 + i],
                            destinos[j0 + j], bloco[i, j]);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException
            or TaskCanceledException or JsonException
            or InvalidOperationException)
        {
            // OSRM fora, lento ou respondendo lixo: cooldown e
            // reta para todo mundo, sem quebrar a busca. O
            // cancelamento do pedido de quem chamou nao e falha
            // do OSRM e continua subindo.
            if (ct.IsCancellationRequested) throw;
            _cooldownAte = DateTimeOffset.UtcNow + CooldownFalha;
        }
        return resultado;
    }

    private async Task<TrechoCaminhada?[,]> ChamarTableAsync(
        IReadOnlyList<(double Latitude, double Longitude)> origens,
        IReadOnlyList<(double Latitude, double Longitude)> destinos,
        CancellationToken ct)
    {
        var coordenadas = origens.Concat(destinos)
            .Select(p => string.Create(CultureInfo.InvariantCulture,
                $"{p.Longitude:F6},{p.Latitude:F6}"));
        var fontes = string.Join(";",
            Enumerable.Range(0, origens.Count));
        var alvos = string.Join(";",
            Enumerable.Range(origens.Count, destinos.Count));
        var url = $"{BaseUrl}/table/v1/foot/"
            + string.Join(";", coordenadas)
            + $"?sources={fontes}&destinations={alvos}"
            + "&annotations=duration,distance";
        var cliente = httpFactory.CreateClient(NomeClienteHttp);
        using var resposta = await cliente.GetAsync(url, ct);
        resposta.EnsureSuccessStatusCode();
        using var documento = JsonDocument.Parse(
            await resposta.Content.ReadAsStringAsync(ct));
        var raiz = documento.RootElement;
        if (raiz.GetProperty("code").GetString() != "Ok")
            throw new InvalidOperationException(
                "OSRM /table sem codigo Ok.");
        var duracoes = raiz.GetProperty("durations");
        var distancias = raiz.GetProperty("distances");
        var resultado =
            new TrechoCaminhada?[origens.Count, destinos.Count];
        for (var i = 0; i < origens.Count; i++)
        for (var j = 0; j < destinos.Count; j++)
        {
            var duracao = duracoes[i][j];
            var distancia = distancias[i][j];
            if (duracao.ValueKind != JsonValueKind.Number
                || distancia.ValueKind != JsonValueKind.Number)
                continue;
            resultado[i, j] = new TrechoCaminhada(
                distancia.GetDouble(), duracao.GetDouble() / 60, true);
        }
        return resultado;
    }

    // Grade de ~11 m: rua muda pouco e a mesma parada pedida de
    // origens vizinhas reaproveita a resposta por 24 h.
    private static string Chave(
        (double Latitude, double Longitude) de,
        (double Latitude, double Longitude) para) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{de.Latitude:F4},{de.Longitude:F4}>{para.Latitude:F4},{para.Longitude:F4}");

    private static void GuardarCache(
        (double Latitude, double Longitude) de,
        (double Latitude, double Longitude) para,
        TrechoCaminhada? trecho)
    {
        if (Cache.Count > CacheTeto) Cache.Clear();
        Cache[Chave(de, para)] =
            (DateTimeOffset.UtcNow + CacheValidade, trecho);
    }

    // So para teste: cache e cooldown sao estaticos de proposito
    // (o servico e scoped, a rua nao muda entre pedidos).
    internal static void LimparEstadoParaTeste()
    {
        Cache.Clear();
        _cooldownAte = DateTimeOffset.MinValue;
    }
}
