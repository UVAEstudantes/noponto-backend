using Microsoft.EntityFrameworkCore;

namespace NoPonto.Application.Rotas;

// Cadeia de linhas forcadas completa (4 a 6 pernas): a pessoa
// ja decidiu as linhas e a ordem, entao a busca e dirigida
// posicao a posicao, so com padroes das linhas pedidas, sem a
// combinatoria da busca comum. E o que permite, por exemplo,
// BRT 12 + BRT 22 + metro linha 4 + metro linha 1 (quatro
// pernas, tres baldeacoes) sem liberar tres trocas para
// qualquer busca no servidor fraco.
public sealed partial class RotaDiretaService
{
    private async Task<IReadOnlyList<CandidataCadeiaForcada>>
        CadeiaForcadaAsync(
            (double Latitude, double Longitude, string Nome) origem,
            (double Latitude, double Longitude, string Nome) destino,
            IReadOnlyList<ParadaProxima> paradasOrigem,
            IReadOnlyList<ParadaProxima> paradasDestino,
            OpcoesRotas opcoes, CancellationToken ct)
    {
        var ocorrenciasPorPosicao =
            new List<IReadOnlyList<OcorrenciaTroca>>();
        for (var i = 0; i < opcoes.Forcadas.Count; i++)
        {
            // Nas pontas, o padrao precisa servir parada perto da
            // origem/destino; no meio, vale a cobertura do padrao.
            var referencia = i == 0 ? paradasOrigem
                : i == opcoes.Forcadas.Count - 1 ? paradasDestino
                : null;
            var ocorrencias = await OcorrenciasDaLinhaForcadaAsync(
                opcoes.Forcadas[i], referencia, opcoes, ct);
            if (ocorrencias.Count == 0) return [];
            ocorrenciasPorPosicao.Add(ocorrencias);
        }
        return CombinarCadeiaForcada(origem, destino, paradasOrigem,
            paradasDestino, ocorrenciasPorPosicao, opcoes.Forcadas,
            opcoes.Ordenacao, opcoes.Prioritarias);
    }

    // Ocorrencias completas dos padroes atuais da linha forcada
    // de uma posicao. A linha e achada pelo codigo guardado com
    // o mesmo casamento das pernas (LinhaCasa): o pre-filtro por
    // sufixo so reduz a leitura, quem decide e o casamento.
    private async Task<IReadOnlyList<OcorrenciaTroca>>
        OcorrenciasDaLinhaForcadaAsync(
            LinhaEspecificada forcada,
            IReadOnlyList<ParadaProxima>? paradasReferencia,
            OpcoesRotas opcoes, CancellationToken ct)
    {
        var codigo = forcada.Codigo;
        var linhas = await db.Linhas.AsNoTracking()
            .Where(x => x.Codigo.EndsWith(codigo))
            .OrderBy(x => x.Codigo.Length).ThenBy(x => x.Codigo)
            .Select(x => new { x.Id, x.Codigo, ModalNome = x.Modal.Nome })
            .Take(200).ToListAsync(ct);
        var linhaIds = linhas
            .Where(x => LinhaCasa(forcada, x.ModalNome, x.Codigo)
                && (opcoes.ModaisPermitidos is null
                    || opcoes.ModaisPermitidos.Contains(
                        ModalChave(x.ModalNome))))
            .Select(x => x.Id).ToArray();
        if (linhaIds.Length == 0) return [];
        var padraoIds = await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => linhaIds.Contains(
                    x.PadraoVersao.PadraoOperacional.Sentido.LinhaId)
                && x.PadraoVersao.PadraoOperacional.VersaoAtualId
                    == x.PadraoVersaoId)
            .Select(x => x.PadraoVersaoId).Distinct().Take(64)
            .ToListAsync(ct);
        if (padraoIds.Count == 0) return [];
        var ocorrencias = await OcorrenciasDosPadroesAsync(
            padraoIds.ToArray(), ct);
        return SelecionarPadroesForcada(
            ocorrencias.Where(x => LinhaCasa(forcada, x.Ocorrencia))
                .ToArray(),
            paradasReferencia);
    }

    // Teto de padroes por posicao da cadeia: no maximo duas
    // variantes por linha e sentido e LimitePadroesPorPosicaoForcada
    // no total. Nas pontas entram primeiro os padroes que servem
    // a parada de referencia mais perto; no meio, os de maior
    // cobertura (mais paradas), que sao os que conectam as
    // trocas dos dois lados.
    internal static IReadOnlyList<OcorrenciaTroca>
        SelecionarPadroesForcada(
            IReadOnlyList<OcorrenciaTroca> ocorrencias,
            IReadOnlyList<ParadaProxima>? paradasReferencia = null)
    {
        var distanciaReferencia = paradasReferencia?
            .ToDictionary(x => x.ParadaId, x => x.DistanciaMetros);
        var padroes = ocorrencias
            .GroupBy(x => x.Ocorrencia.PadraoVersaoId)
            .Select(g => (
                PadraoVersaoId: g.Key,
                Ocorrencia: g.First().Ocorrencia,
                Paradas: g.Select(x => x.Ocorrencia.ParadaId)
                    .Distinct().Count(),
                Distancia: distanciaReferencia is null
                    ? double.PositiveInfinity
                    : g.Where(x => distanciaReferencia.ContainsKey(
                            x.Ocorrencia.ParadaId))
                        .Select(x => distanciaReferencia[
                            x.Ocorrencia.ParadaId])
                        .DefaultIfEmpty(double.PositiveInfinity).Min()))
            .OrderBy(x => distanciaReferencia is null ? 0 : 1)
            .ThenBy(x => distanciaReferencia is null
                ? -x.Paradas : x.Distancia)
            .ThenByDescending(x => x.Paradas)
            .ThenBy(x => x.Ocorrencia.LinhaCodigo, StringComparer.Ordinal)
            .ToArray();
        var escolhidos = new HashSet<Guid>();
        var variantesPorLinha = new Dictionary<(Guid, Guid), int>();
        foreach (var padrao in padroes)
        {
            if (escolhidos.Count >= LimitePadroesPorPosicaoForcada) break;
            // Nas pontas, padrao que nao serve nenhuma parada de
            // referencia nao vira perna: nao gasta vaga do teto.
            if (distanciaReferencia is not null
                && double.IsPositiveInfinity(padrao.Distancia)) continue;
            var chave = (padrao.Ocorrencia.LinhaId,
                padrao.Ocorrencia.SentidoId);
            variantesPorLinha.TryGetValue(chave, out var variantes);
            if (variantes >= 2) continue;
            variantesPorLinha[chave] = variantes + 1;
            escolhidos.Add(padrao.PadraoVersaoId);
        }
        return ocorrencias
            .Where(x => escolhidos.Contains(x.Ocorrencia.PadraoVersaoId))
            .ToArray();
    }

    private sealed record ParcialCadeia(
        PernaCandidata[] Pernas, double[] DistanciasTroca,
        double TempoParcial);

    // Combina a cadeia posicao a posicao: a primeira perna sai
    // das paradas da origem, a ultima chega nas do destino e
    // cada troca e na mesma parada, na mesma estacao de BRT
    // (sem caminhada nem penalidade, alem do raio) ou com
    // caminhada de ate RaioTrocaMetros, igual a busca comum.
    // Sem corte pela reta
    // origem-destino: desvio em cadeia forcada e escolha de quem
    // pediu as linhas. Dominancia e teto de parciais entre
    // posicoes mantem o custo limitado mesmo com 6 pernas.
    internal static IReadOnlyList<CandidataCadeiaForcada>
        CombinarCadeiaForcada(
            (double Latitude, double Longitude, string Nome) origem,
            (double Latitude, double Longitude, string Nome) destino,
            IReadOnlyList<ParadaProxima> paradasOrigem,
            IReadOnlyList<ParadaProxima> paradasDestino,
            IReadOnlyList<IReadOnlyList<OcorrenciaTroca>>
                ocorrenciasPorPosicao,
            IReadOnlyList<LinhaEspecificada> forcadas,
            string ordenacao = "tempo",
            IReadOnlyList<LinhaEspecificada>? linhasPrioritarias = null)
    {
        var total = ocorrenciasPorPosicao.Count;
        if (total < 2 || forcadas.Count != total
            || ocorrenciasPorPosicao.Any(x => x.Count == 0)) return [];
        var origemPorParada = paradasOrigem.ToDictionary(x => x.ParadaId);
        var destinoPorParada = paradasDestino.ToDictionary(x => x.ParadaId);

        // Padroes de cada posicao com ocorrencias deduplicadas
        // por parada e ordenadas: e o material das pernas.
        var padroesPorPosicao = ocorrenciasPorPosicao.Select(
            ocorrencias => ocorrencias
                .GroupBy(x => x.Ocorrencia.PadraoVersaoId)
                .Select(g => g
                    .GroupBy(x => x.Ocorrencia.ParadaId)
                    .Select(x => x.OrderBy(y => y.Ocorrencia.Ordem).First())
                    .OrderBy(x => x.Ocorrencia.Ordem).ToArray())
                .ToArray()).ToArray();
        // Grade das paradas da posicao seguinte, para o
        // desembarque de uma perna so nascer onde a proxima linha
        // alcanca a pe. Na ultima posicao, o desembarque e o
        // destino e nao precisa de grade.
        var gradesSeguinte = new Dictionary<(long, long),
            List<ParadaProxima>>?[total];
        for (var i = 0; i < total - 1; i++)
            gradesSeguinte[i] = GradeParadas(
                ocorrenciasPorPosicao[i + 1]
                    .Select(ParadaDaTroca).DistinctBy(x => x.ParadaId),
                x => (x.Latitude, x.Longitude));
        // Chaves de estacao das paradas de BRT da posicao
        // seguinte, para o desembarque na mesma estacao nascer
        // mesmo alem do raio de troca a pe.
        var estacoesSeguinte = new HashSet<string>?[total];
        for (var i = 0; i < total - 1; i++)
            estacoesSeguinte[i] = ocorrenciasPorPosicao[i + 1]
                .Where(x => ModalChave(x.Ocorrencia.ModalNome) == "brt")
                .SelectMany(x => ChavesEstacao(ParadaDaTroca(x)))
                .ToHashSet();
        bool AlcancaSeguinte(int posicao, OcorrenciaTroca desembarque) =>
            gradesSeguinte[posicao] is not { } grade
            || VizinhosGrade(grade, desembarque.Latitude,
                    desembarque.Longitude).Any(parada =>
                    DistanciaMetros(desembarque.Latitude,
                        desembarque.Longitude, parada.Latitude,
                        parada.Longitude) <= RaioTrocaMetros)
            || (ModalChave(desembarque.Ocorrencia.ModalNome) == "brt"
                && estacoesSeguinte[posicao] is { } estacoes
                && ChavesEstacao(ParadaDaTroca(desembarque))
                    .Any(estacoes.Contains));

        // Primeira posicao: embarque perto da origem.
        var parciais = new List<ParcialCadeia>();
        foreach (var padrao in padroesPorPosicao[0])
        {
            if (parciais.Count >= LimitePernasGeradasCadeiaForcada) break;
            foreach (var embarque in padrao.Where(x =>
                origemPorParada.ContainsKey(x.Ocorrencia.ParadaId)))
            {
                var paradaEmbarque = origemPorParada[embarque.Ocorrencia.ParadaId];
                foreach (var desembarque in padrao.Where(x =>
                    x.Ocorrencia.Ordem > embarque.Ocorrencia.Ordem
                    && x.Ocorrencia.ParadaId != embarque.Ocorrencia.ParadaId
                    && AlcancaSeguinte(0, x)))
                {
                    var paradaDesembarque = ParadaDaTroca(desembarque);
                    var distancia = DistanciaViagem(embarque.Ocorrencia,
                        desembarque.Ocorrencia, paradaEmbarque,
                        paradaDesembarque);
                    if (distancia < DistanciaMinimaPernaMetros) continue;
                    var perna = new PernaCandidata(embarque.Ocorrencia,
                        desembarque.Ocorrencia, paradaEmbarque,
                        paradaDesembarque, distancia);
                    parciais.Add(new([perna], [],
                        TempoCaminhada(paradaEmbarque.DistanciaMetros)
                        + EsperaModal(ModalChave(embarque.Ocorrencia.ModalNome))
                        + distancia / VelocidadeModal(
                            ModalChave(embarque.Ocorrencia.ModalNome))));
                    if (parciais.Count >= LimitePernasGeradasCadeiaForcada)
                        break;
                }
                if (parciais.Count >= LimitePernasGeradasCadeiaForcada) break;
            }
        }
        parciais = PodarParciaisCadeia(parciais, destino,
            linhasPrioritarias);

        for (var posicao = 1; posicao < total && parciais.Count > 0;
            posicao++)
        {
            var ultima = posicao == total - 1;
            // Embarques desta posicao por parada, em grade, para
            // cada parcial achar os que alcanca a pe.
            var embarquesPorParada = padroesPorPosicao[posicao]
                .SelectMany(padrao => padrao.Select(ocorrencia =>
                    (Padrao: padrao, Embarque: ocorrencia)))
                .GroupBy(x => x.Embarque.Ocorrencia.ParadaId)
                .Select(g => (
                    Parada: ParadaDaTroca(g.First().Embarque),
                    Entradas: g.ToArray()))
                .ToArray();
            var gradeEmbarques = GradeParadas(embarquesPorParada,
                x => (x.Parada.Latitude, x.Parada.Longitude));
            var estacoesEmbarques = IndiceEstacoes(embarquesPorParada,
                x => x.Parada,
                x => x.Entradas.Any(e => ModalChave(
                    e.Embarque.Ocorrencia.ModalNome) == "brt"));
            // Linha repetida em posicoes vizinhas so quando a
            // pessoa pediu a mesma linha duas vezes seguidas.
            var repetidaPedida = forcadas[posicao].Modal
                    == forcadas[posicao - 1].Modal
                && forcadas[posicao].Codigo == forcadas[posicao - 1].Codigo;
            var novas = new List<ParcialCadeia>();
            foreach (var parcial in parciais)
            {
                var desembarqueAnterior = parcial.Pernas[^1].ParadaDesembarque;
                foreach (var (paradaEmbarque, entradas) in CandidatosTroca(
                    gradeEmbarques, estacoesEmbarques,
                    desembarqueAnterior, x => x.Parada))
                {
                    foreach (var (padrao, embarque) in entradas)
                    {
                        if (!repetidaPedida
                            && embarque.Ocorrencia.LinhaId
                                == parcial.Pernas[^1].Embarque.LinhaId)
                            continue;
                        foreach (var desembarque in padrao.Where(x =>
                            x.Ocorrencia.Ordem > embarque.Ocorrencia.Ordem
                            && x.Ocorrencia.ParadaId
                                != embarque.Ocorrencia.ParadaId
                            && (ultima
                                ? destinoPorParada.ContainsKey(
                                    x.Ocorrencia.ParadaId)
                                : AlcancaSeguinte(posicao, x))))
                        {
                            var paradaDesembarque = ultima
                                ? destinoPorParada[
                                    desembarque.Ocorrencia.ParadaId]
                                : ParadaDaTroca(desembarque);
                            var distancia = DistanciaViagem(
                                embarque.Ocorrencia,
                                desembarque.Ocorrencia, paradaEmbarque,
                                paradaDesembarque);
                            if (distancia < DistanciaMinimaPernaMetros)
                                continue;
                            var perna = new PernaCandidata(
                                embarque.Ocorrencia,
                                desembarque.Ocorrencia, paradaEmbarque,
                                paradaDesembarque, distancia);
                            var distanciaTroca = DistanciaTroca(
                                parcial.Pernas[^1], perna);
                            if (distanciaTroca > RaioTrocaMetros)
                                continue;
                            var tempo = parcial.TempoParcial
                                + PenalidadeTroca(
                                    parcial.Pernas[^1], perna)
                                + TempoCaminhada(distanciaTroca)
                                + EsperaModal(ModalChave(
                                    embarque.Ocorrencia.ModalNome))
                                + distancia / VelocidadeModal(ModalChave(
                                    embarque.Ocorrencia.ModalNome))
                                + (ultima
                                    ? TempoCaminhada(
                                        paradaDesembarque.DistanciaMetros)
                                    : 0);
                            novas.Add(new(
                                [.. parcial.Pernas, perna],
                                [.. parcial.DistanciasTroca,
                                    distanciaTroca],
                                tempo));
                            if (novas.Count
                                >= LimitePernasGeradasCadeiaForcada) break;
                        }
                        if (novas.Count
                            >= LimitePernasGeradasCadeiaForcada) break;
                    }
                    if (novas.Count >= LimitePernasGeradasCadeiaForcada)
                        break;
                }
                if (novas.Count >= LimitePernasGeradasCadeiaForcada) break;
            }
            parciais = ultima
                ? novas
                : PodarParciaisCadeia(novas, destino, linhasPrioritarias);
        }

        double Criterio(ParcialCadeia x) => ordenacao == "caminhada"
            ? x.Pernas[0].ParadaEmbarque.DistanciaMetros
                + x.DistanciasTroca.Sum()
                + x.Pernas[^1].ParadaDesembarque.DistanciaMetros
            : x.TempoParcial - BonusLinhaPreferidaMinutos
                * PernasPrioritarias(x.Pernas, linhasPrioritarias);
        return parciais
            .GroupBy(x => string.Join(";", x.Pernas.Select(perna =>
                perna.Embarque.LinhaId + "|" + perna.Embarque.SentidoId
                + "|" + perna.ParadaEmbarque.ParadaId
                + "|" + perna.ParadaDesembarque.ParadaId)))
            .Select(g => g.OrderBy(x => x.TempoParcial).First())
            .OrderBy(Criterio)
            .ThenBy(x => x.TempoParcial)
            .LimitarPoolEquivalentes(PoolCadeiaForcada,
                x => ChaveEstrutura(x.Pernas))
            .Select(x => new CandidataCadeiaForcada(
                x.Pernas, x.DistanciasTroca, x.TempoParcial))
            .ToArray();
    }

    // Dominancia entre posicoes da cadeia: mesma sequencia de
    // linhas/sentidos desembarcando na mesma parada, so a parcial
    // mais rapida; teto pela heuristica tempo + reta restante,
    // com bonus de linha prioritaria igual ao resto da busca.
    private static List<ParcialCadeia> PodarParciaisCadeia(
        List<ParcialCadeia> parciais,
        (double Latitude, double Longitude, string Nome) destino,
        IReadOnlyList<LinhaEspecificada>? linhasPrioritarias)
    {
        return parciais
            .GroupBy(x => x.Pernas[^1].ParadaDesembarque.ParadaId + ";"
                + string.Join(";", x.Pernas.Select(perna =>
                    perna.Embarque.LinhaId + "|"
                    + perna.Embarque.SentidoId)))
            .Select(g => g.OrderBy(x => x.TempoParcial).First())
            .OrderBy(x => x.TempoParcial
                + DistanciaMetros(
                    x.Pernas[^1].ParadaDesembarque.Latitude,
                    x.Pernas[^1].ParadaDesembarque.Longitude,
                    destino.Latitude, destino.Longitude) / 650
                - BonusLinhaPreferidaMinutos
                    * PernasPrioritarias(x.Pernas, linhasPrioritarias))
            .Take(LimiteParciaisCadeiaForcada).ToList();
    }
}
