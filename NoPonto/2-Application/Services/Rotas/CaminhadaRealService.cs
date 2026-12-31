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
//   Osrm__BaseUrl=http://osrm:5000 (padrao)
// O container do OSRM roda na mesma rede Docker da API
// (noponto_default) com alias osrm, sem exposicao externa.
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
        double DistanciaMetros, double TempoMinutos, bool Real)
    {
        // Tracado pelas ruas em [latitude, longitude], vindo do
        // /route completo (simplified corta zigzag de passarela/escada). Vazio ate buscar (so as opcoes
        // escolhidas buscam) ou quando o /route nao respondeu:
        // a etapa entao desenha a reta entre as pontas.
        public double[][] Geometria { get; init; } = [];

        // Entrada/saida da estacao usada como ponta do trecho
        // no lugar do ponto da plataforma, quando o OSM tem o
        // acesso mapeado. Nome vai para a descricao da etapa
        // ("saia pelo Acesso C") e o ponto ancora o tracado e
        // a reta de fallback na porta da estacao.
        public string? AcessoNome { get; init; }
        public double? AcessoLatitude { get; init; }
        public double? AcessoLongitude { get; init; }
    }

    private static readonly ConcurrentDictionary<string,
        (DateTimeOffset Expira, TrechoCaminhada? Trecho)> Cache = new();
    private static readonly ConcurrentDictionary<string,
        (DateTimeOffset Expira, double[][] Geometria)> CacheGeometria = new();
    // Teto de pontos do tracado a pe na resposta: simplified do
    // OSRM ja enxuga, o teto protege payload em caminhada longa.
    internal const int MaximoPontosGeometria = 300;
    private static DateTimeOffset _cooldownAte = DateTimeOffset.MinValue;

    public bool Habilitado =>
        !bool.TryParse(configuracao["Osrm:Habilitado"], out var ligado)
        || ligado;

    private string BaseUrl =>
        (configuracao["Osrm:BaseUrl"] is { Length: > 0 } url
            ? url : "http://osrm:5000").TrimEnd('/');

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


    // Tracados pelas ruas dos pares pedidos, na mesma ordem.
    // So as opcoes escolhidas chamam (ate ~10 rotas, pares
    // distintos), nunca o pool inteiro: /route e uma chamada
    // por par, em paralelo com teto e mesmo orcamento/cooldown
    // do /table. Par sem resposta volta vazio e a etapa desenha
    // a reta; tempo/distancia reais do /table nao mudam.
    internal async Task<double[][][]> GeometriasAsync(
        IReadOnlyList<((double Latitude, double Longitude) De,
            (double Latitude, double Longitude) Para)> pares,
        CancellationToken ct)
    {
        var resultado = pares.Select(_ => Array.Empty<double[]>())
            .ToArray();
        if (!Habilitado || pares.Count == 0) return resultado;
        var faltando = new List<int>();
        for (var i = 0; i < pares.Count; i++)
        {
            if (CacheGeometria.TryGetValue(
                    Chave(pares[i].De, pares[i].Para), out var emCache)
                && emCache.Expira > DateTimeOffset.UtcNow)
                resultado[i] = emCache.Geometria;
            else
                faltando.Add(i);
        }
        if (faltando.Count == 0
            || DateTimeOffset.UtcNow < _cooldownAte)
            return resultado;
        using var orcamento = CancellationTokenSource
            .CreateLinkedTokenSource(ct);
        orcamento.CancelAfter(OrcamentoTotal);
        using var semaforo = new SemaphoreSlim(8);
        try
        {
            await Task.WhenAll(faltando.Select(async i =>
            {
                await semaforo.WaitAsync(orcamento.Token);
                try
                {
                    resultado[i] = await ChamarRouteAsync(
                        pares[i].De, pares[i].Para, orcamento.Token);
                    if (CacheGeometria.Count > CacheTeto)
                        CacheGeometria.Clear();
                    CacheGeometria[Chave(pares[i].De, pares[i].Para)] =
                        (DateTimeOffset.UtcNow + CacheValidade,
                            resultado[i]);
                }
                finally { semaforo.Release(); }
            }));
        }
        catch (Exception ex) when (ex is HttpRequestException
            or TaskCanceledException or JsonException
            or InvalidOperationException)
        {
            if (ct.IsCancellationRequested) throw;
            _cooldownAte = DateTimeOffset.UtcNow + CooldownFalha;
        }
        return resultado;
    }

    private async Task<double[][]> ChamarRouteAsync(
        (double Latitude, double Longitude) de,
        (double Latitude, double Longitude) para,
        CancellationToken ct)
    {
        string Coord((double Latitude, double Longitude) p) =>
            string.Create(CultureInfo.InvariantCulture,
                $"{p.Longitude:F6},{p.Latitude:F6}");
        var url = $"{BaseUrl}/route/v1/foot/{Coord(de)};{Coord(para)}"
            + "?overview=full&geometries=geojson";
        var cliente = httpFactory.CreateClient(NomeClienteHttp);
        using var resposta = await cliente.GetAsync(url, ct);
        resposta.EnsureSuccessStatusCode();
        using var documento = JsonDocument.Parse(
            await resposta.Content.ReadAsStringAsync(ct));
        var raiz = documento.RootElement;
        if (raiz.GetProperty("code").GetString() != "Ok")
            return [];
        var rotas = raiz.GetProperty("routes");
        if (rotas.GetArrayLength() == 0) return [];
        var coordenadas = rotas[0].GetProperty("geometry")
            .GetProperty("coordinates");
        var pontos = new List<double[]>();
        foreach (var coordenada in coordenadas.EnumerateArray())
        {
            // GeoJSON e [longitude, latitude]; a resposta da rota
            // usa [latitude, longitude] em toda geometria.
            var ponto = new[]
            {
                coordenada[1].GetDouble(), coordenada[0].GetDouble()
            };
            if (pontos.Count == 0
                || pontos[^1][0] != ponto[0]
                || pontos[^1][1] != ponto[1])
                pontos.Add(ponto);
        }
        if (pontos.Count < 2) return [];
        // Liga o tracado as pontas pedidas so quando o snap esta
        // perto. Ponto de POI/estacao pode cair no meio do campus
        // ou da via ferrea, longe da rua/entrada: ligar forcado
        // desenharia reta atravessando quadra ate o lado errado.
        // Nesse caso o tracado termina no snap (a rua de acesso).
        static double Metros(double[] ponto,
            (double Latitude, double Longitude) alvo)
        {
            var dLat = (ponto[0] - alvo.Latitude) * 111_320;
            var dLon = (ponto[1] - alvo.Longitude) * 111_320
                * Math.Cos(alvo.Latitude * Math.PI / 180);
            return Math.Sqrt(dLat * dLat + dLon * dLon);
        }
        if (Metros(pontos[0], de) is > 0 and <= 30)
            pontos.Insert(0, [de.Latitude, de.Longitude]);
        if (Metros(pontos[^1], para) is > 0 and <= 30)
            pontos.Add([para.Latitude, para.Longitude]);
        if (pontos.Count <= MaximoPontosGeometria)
            return pontos.ToArray();
        var passo = (double)(pontos.Count - 1)
            / (MaximoPontosGeometria - 1);
        return Enumerable.Range(0, MaximoPontosGeometria)
            .Select(i => pontos[(int)Math.Round(i * passo)])
            .ToArray();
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
        CacheGeometria.Clear();
        _cooldownAte = DateTimeOffset.MinValue;
    }
}
