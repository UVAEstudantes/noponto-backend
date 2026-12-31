namespace NoPonto.Application.Rotas;

// Refinamento da caminhada das opcoes do pool com o OSRM foot:
// candidatos e pools continuam nascendo da linha reta com fator
// de correcao e so os trechos a pe das opcoes que chegaram ao
// pool (dezenas) vao para o /table, em tres lotes: origem ate
// cada embarque distinto, cada desembarque final distinto ate o
// destino e a matriz das trocas. Trecho sem resposta plausivel
// fica na reta rotulada; tempo total e caminhada da opcao sao
// ajustados pela diferenca antes da selecao diversa, entao a
// ordenacao ja usa a rua real.
public sealed partial class RotaDiretaService
{
    // Trechos a pe refinados de uma opcao, na ordem da viagem.
    // Null e trecho que ficou na reta estimada.
    internal sealed record CaminhadaOpcao(
        CaminhadaRealService.TrechoCaminhada? Inicio,
        IReadOnlyList<CaminhadaRealService.TrechoCaminhada?> Trocas,
        CaminhadaRealService.TrechoCaminhada? Fim);

    private async Task<OpcaoRota[]> RefinarCaminhadaAsync(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        OpcaoRota[] pool, CancellationToken ct)
    {
        if (caminhadaReal is null || !caminhadaReal.Habilitado
            || pool.Length == 0)
            return pool;

        var pernasPorOpcao = pool.Select(PernasDaOpcao).ToArray();
        var embarques = pernasPorOpcao
            .Select(x => (x[0].ParadaEmbarque.Latitude,
                x[0].ParadaEmbarque.Longitude))
            .Distinct().ToArray();
        var desembarques = pernasPorOpcao
            .Select(x => (x[^1].ParadaDesembarque.Latitude,
                x[^1].ParadaDesembarque.Longitude))
            .Distinct().ToArray();
        // Troca na mesma estacao de BRT nao tem trecho a pe e
        // nem entra na matriz do OSRM.
        var trocasAPe = pernasPorOpcao
            .SelectMany(x => Enumerable.Range(0, x.Length - 1)
                .Where(i => !MesmaEstacaoBrt(x[i], x[i + 1]))
                .Select(i => (Anterior: x[i], Seguinte: x[i + 1])))
            .ToArray();
        var trocaDesembarques = trocasAPe
            .Select(x => (x.Anterior.ParadaDesembarque.Latitude,
                x.Anterior.ParadaDesembarque.Longitude))
            .Distinct().ToArray();
        var trocaEmbarques = trocasAPe
            .Select(x => (x.Seguinte.ParadaEmbarque.Latitude,
                x.Seguinte.ParadaEmbarque.Longitude))
            .Distinct().ToArray();

        var inicio = await caminhadaReal.MatrizAsync(
            [(origem.Latitude, origem.Longitude)], embarques, ct);
        var fim = await caminhadaReal.MatrizAsync(
            desembarques, [(destino.Latitude, destino.Longitude)], ct);
        var trocas = trocaDesembarques.Length == 0
            ? new CaminhadaRealService.TrechoCaminhada?[0, 0]
            : await caminhadaReal.MatrizAsync(
                trocaDesembarques, trocaEmbarques, ct);

        int Indice(
            (double Latitude, double Longitude)[] lista,
            ParadaProxima parada) => Array.IndexOf(lista,
                (parada.Latitude, parada.Longitude));

        return pool.Select((opcao, indice) =>
        {
            var pernas = pernasPorOpcao[indice];
            var trechoInicio = Plausivel(
                inicio[0, Indice(embarques, pernas[0].ParadaEmbarque)],
                pernas[0].ParadaEmbarque.DistanciaMetros);
            var trechoFim = Plausivel(
                fim[Indice(desembarques, pernas[^1].ParadaDesembarque), 0],
                pernas[^1].ParadaDesembarque.DistanciaMetros);
            var distanciasTroca = DistanciasTrocaDaOpcao(opcao);
            var trechosTroca = distanciasTroca.Select((reta, i) =>
                MesmaEstacaoBrt(pernas[i], pernas[i + 1])
                    ? null
                    : Plausivel(
                        trocas[Indice(trocaDesembarques,
                                pernas[i].ParadaDesembarque),
                            Indice(trocaEmbarques,
                                pernas[i + 1].ParadaEmbarque)],
                        reta)).ToArray();

            var trechos = new[] { trechoInicio }
                .Concat(trechosTroca).Append(trechoFim).ToArray();
            var retas = new[]
                {
                    pernas[0].ParadaEmbarque.DistanciaMetros
                }
                .Concat(distanciasTroca)
                .Append(pernas[^1].ParadaDesembarque.DistanciaMetros)
                .ToArray();
            var deltaTempo = 0.0;
            var deltaDistancia = 0.0;
            for (var i = 0; i < trechos.Length; i++)
            {
                if (trechos[i] is not { } trecho) continue;
                deltaTempo += trecho.TempoMinutos
                    - TempoCaminhada(retas[i]);
                deltaDistancia += trecho.DistanciaMetros
                    - retas[i] * FatorCaminhadaLinhaReta;
            }
            if (trechos.All(x => x is null)) return opcao;
            return opcao with
            {
                TempoTotalMinutos = opcao.TempoTotalMinutos + deltaTempo,
                CaminhadaMetros = Math.Max(0,
                    opcao.CaminhadaMetros + deltaDistancia),
                Caminhada = new CaminhadaOpcao(
                    trechoInicio, trechosTroca, trechoFim)
            };
        }).ToArray();
    }


    // Busca o tracado pelas ruas so dos trechos reais das
    // opcoes escolhidas (inicio, trocas e fim distintos) e
    // anexa em cada trecho. Trecho na reta nao busca: etapa
    // desenha a reta rotulada. Falha do /route mantem tempo e
    // distancia reais e so o desenho volta para a reta.
    private async Task<IReadOnlyList<OpcaoRota>> AnexarGeometriasCaminhadaAsync(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        IReadOnlyList<OpcaoRota> escolhidas, CancellationToken ct)
    {
        if (caminhadaReal is null || !caminhadaReal.Habilitado)
            return escolhidas;
        var pares = new List<((double, double), (double, double))>();
        var indicePorPar = new Dictionary<string, int>();
        int Registrar((double, double) de, (double, double) para)
        {
            var chave = $"{de}>{para}";
            if (!indicePorPar.TryGetValue(chave, out var indice))
            {
                indice = pares.Count;
                indicePorPar[chave] = indice;
                pares.Add((de, para));
            }
            return indice;
        }
        // Indices por opcao: inicio, trocas..., fim (-1 = reta).
        var indices = escolhidas.Select(opcao =>
        {
            var pernas = PernasDaOpcao(opcao);
            var lista = new List<int>
            {
                opcao.Caminhada?.Inicio is null ? -1 : Registrar(
                    (origem.Latitude, origem.Longitude),
                    (pernas[0].ParadaEmbarque.Latitude,
                        pernas[0].ParadaEmbarque.Longitude))
            };
            for (var i = 0; i + 1 < pernas.Length; i++)
                lista.Add(opcao.Caminhada is not null
                        && i < opcao.Caminhada.Trocas.Count
                        && opcao.Caminhada.Trocas[i] is not null
                    ? Registrar(
                        (pernas[i].ParadaDesembarque.Latitude,
                            pernas[i].ParadaDesembarque.Longitude),
                        (pernas[i + 1].ParadaEmbarque.Latitude,
                            pernas[i + 1].ParadaEmbarque.Longitude))
                    : -1);
            lista.Add(opcao.Caminhada?.Fim is null ? -1 : Registrar(
                (pernas[^1].ParadaDesembarque.Latitude,
                    pernas[^1].ParadaDesembarque.Longitude),
                (destino.Latitude, destino.Longitude)));
            return lista;
        }).ToArray();
        if (pares.Count == 0) return escolhidas;
        var geometrias = await caminhadaReal.GeometriasAsync(pares, ct);
        CaminhadaRealService.TrechoCaminhada? ComGeometria(
            CaminhadaRealService.TrechoCaminhada? trecho, int indice) =>
            trecho is null || indice < 0
                || geometrias[indice].Length < 2
                ? trecho
                : trecho with { Geometria = geometrias[indice] };
        return escolhidas.Select((opcao, i) =>
            opcao.Caminhada is null ? opcao : opcao with
            {
                Caminhada = new CaminhadaOpcao(
                    ComGeometria(opcao.Caminhada.Inicio, indices[i][0]),
                    opcao.Caminhada.Trocas.Select((trecho, j) =>
                        ComGeometria(trecho, indices[i][j + 1])).ToArray(),
                    ComGeometria(opcao.Caminhada.Fim, indices[i][^1]))
            }).ToList();
    }

    // Resposta do OSRM fora do plausivel para a reta conhecida
    // (snap em rua errada, volta absurda) nao entra: fica a
    // reta estimada, que erra menos que um caminho errado.
    internal static CaminhadaRealService.TrechoCaminhada? Plausivel(
        CaminhadaRealService.TrechoCaminhada? trecho,
        double distanciaLinhaRetaMetros)
    {
        if (trecho is null) return null;
        if (distanciaLinhaRetaMetros < 1)
            return trecho.DistanciaMetros < 50 ? trecho : null;
        return trecho.DistanciaMetros >= distanciaLinhaRetaMetros * 0.8
            && trecho.DistanciaMetros
                <= distanciaLinhaRetaMetros * 4 + 500
            && trecho.TempoMinutos > 0
            ? trecho : null;
    }
}
