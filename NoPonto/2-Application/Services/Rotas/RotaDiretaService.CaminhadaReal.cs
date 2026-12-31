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
        var trocaDesembarques = pernasPorOpcao
            .SelectMany(x => x.SkipLast(1)
                .Select(p => (p.ParadaDesembarque.Latitude,
                    p.ParadaDesembarque.Longitude)))
            .Distinct().ToArray();
        var trocaEmbarques = pernasPorOpcao
            .SelectMany(x => x.Skip(1)
                .Select(p => (p.ParadaEmbarque.Latitude,
                    p.ParadaEmbarque.Longitude)))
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
                Plausivel(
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
