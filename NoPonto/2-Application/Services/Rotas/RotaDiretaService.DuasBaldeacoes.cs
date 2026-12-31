using Microsoft.EntityFrameworkCore;

namespace NoPonto.Application.Rotas;

// Segunda baldeacao e linhas pedidas pela pessoa, separadas do
// servico principal para o arquivo nao virar monolito: descoberta
// da perna do meio pelas paradas vizinhas dos pontos de troca,
// combinacao das tres pernas e casamento de linha preferida ou
// forcada com a perna.
public sealed partial class RotaDiretaService
{
    // Descobre a perna do meio e combina as duas baldeacoes:
    // paradas vizinhas dos pontos de troca dos dois lados, padroes
    // que servem vizinha dos dois lados na ordem, ocorrencias
    // completas so desses padroes (com cache) e combinacao pura.
    private async Task<IReadOnlyList<CandidataDuasBaldeacoes>> DuasBaldeacoesAsync(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        ContextoBaldeacao contexto, OpcoesRotas opcoes, CancellationToken ct)
    {
        var entradasA = EntradasPrimeiraPerna(origem, destino,
            contexto.Embarques, contexto.OcorrenciasA,
            opcoes.ModaisPermitidos, opcoes.Prioritarias);
        var entradasB = EntradasUltimaPerna(origem, destino,
            contexto.Desembarques, contexto.OcorrenciasB,
            opcoes.ModaisPermitidos, opcoes.Prioritarias);
        if (entradasA.Count == 0 || entradasB.Count == 0) return [];
        var referenciasA = SelecionarReferenciasTroca(
            entradasA, true, destino, opcoes.Prioritarias);
        var referenciasB = SelecionarReferenciasTroca(
            entradasB, false, origem, opcoes.Prioritarias);
        var vizinhasA = await ParadasVizinhasAsync(referenciasA, ct);
        var vizinhasB = await ParadasVizinhasAsync(referenciasB, ct);
        if (vizinhasA.Count == 0 || vizinhasB.Count == 0) return [];
        var paradasLadoA = vizinhasA.Select(x => x.ParadaId)
            .Distinct().Take(LimiteParadasVizinhas).ToHashSet();
        var paradasLadoB = vizinhasB.Select(x => x.ParadaId)
            .Distinct().Take(LimiteParadasVizinhas).ToHashSet();
        var ocorrenciasVizinhas = await OcorrenciasDasParadasAsync(
            paradasLadoA.Concat(paradasLadoB).Distinct().ToArray(), ct);
        var padroesDasPontas = contexto.Embarques.Keys
            .Concat(contexto.Desembarques.Keys).ToHashSet();
        var padroesMeio = SelecionarPadroesMeio(origem, destino,
            ocorrenciasVizinhas, paradasLadoA, paradasLadoB,
            padroesDasPontas, opcoes.ModaisPermitidos, opcoes.Prioritarias);
        if (padroesMeio.Length == 0) return [];
        var ocorrenciasMeio = await OcorrenciasDosPadroesAsync(padroesMeio, ct);
        return CombinarDuasBaldeacoes(origem, destino, contexto.Embarques,
            contexto.Desembarques, contexto.OcorrenciasA, ocorrenciasMeio,
            contexto.OcorrenciasB, opcoes.ModaisPermitidos,
            opcoes.Ordenacao, opcoes.Prioritarias, opcoes.Forcadas);
    }

    // Paradas com linha ativa a ate RaioTrocaMetros de cada ponto
    // de troca de referencia, mais as plataformas da mesma
    // estacao da referencia (mesmo ParadaPaiId, mae/filha ou
    // mesmo nome sem a plataforma), que podem ficar alem do
    // raio: sem elas a perna do meio de BRT nao e descoberta
    // quando a troca e dentro da estacao. ST_DWithin em geometry
    // (graus) usa o indice GiST das paradas; a distancia exata e
    // conferida aqui com as coordenadas devolvidas. A parte da
    // estacao vai em consulta separada, com igualdade no
    // ParadaPaiId (indexado) e no nome normalizado, para nao
    // quebrar o uso do GiST da parte geografica com um OR.
    // Ids sao Guid gerados pelo banco e formatados sem texto
    // livre, sem injecao possivel.
    private async Task<List<ParadaVizinha>> ParadasVizinhasAsync(
        Guid[] referencias, CancellationToken ct)
    {
        var resultado = new List<ParadaVizinha>();
        foreach (var lote in referencias.Chunk(500))
        {
            var ids = string.Join(",", lote.Select(x => $"'{x}'"));
            var colunas = """
                ref."Id" AS "ReferenciaId", p."Id" AS "ParadaId",
                    p."ParadaPaiId" AS "ParadaPaiId",
                    p."Nome" AS "Nome",
                    ST_Y(p."Localizacao") AS "Latitude",
                    ST_X(p."Localizacao") AS "Longitude",
                    ref."Nome" AS "ReferenciaNome",
                    ref."ParadaPaiId" AS "ReferenciaParadaPaiId",
                    ST_Y(ref."Localizacao") AS "ReferenciaLatitude",
                    ST_X(ref."Localizacao") AS "ReferenciaLongitude"
                """;
            var ativa = """
                EXISTS (SELECT 1 FROM "OcorrenciasParadasPadroes" o
                      JOIN "PadroesVersoes" v ON v."Id" = o."PadraoVersaoId"
                      JOIN "PadroesOperacionais" po
                          ON po."Id" = v."PadraoOperacionalId"
                          AND po."VersaoAtualId" = v."Id"
                      WHERE o."ParadaId" = p."Id")
                """;
            var sql = $"""
                SELECT {colunas}
                FROM "Paradas" ref
                JOIN "Paradas" p
                    ON ST_DWithin(p."Localizacao", ref."Localizacao", 0.0055)
                WHERE ref."Id" IN ({ids}) AND {ativa}
                LIMIT 30000;
                """;
            // Mesma estacao: mae/filha ou plataformas da mesma
            // mae, e nome igual sem o sufixo de plataforma
            // ("Terminal Alvorada :: Plataforma A16/A18" ou
            // "Alvorada A16/A18"). O nome so expande quando um
            // dos lados tem cara de plataforma, para parada
            // comum de mesmo nome longe nao entrar.
            var sqlEstacao = $"""
                SELECT {colunas}
                FROM "Paradas" ref
                JOIN "Paradas" p
                    ON (p."ParadaPaiId" IS NOT NULL
                        AND (p."ParadaPaiId" = ref."ParadaPaiId"
                            OR p."ParadaPaiId" = ref."Id"))
                    OR ref."ParadaPaiId" = p."Id"
                WHERE ref."Id" IN ({ids}) AND {ativa}
                UNION ALL
                SELECT {colunas}
                FROM "Paradas" ref
                JOIN "Paradas" p
                    ON regexp_replace(
                        lower(trim(split_part(p."Nome", '::', 1))),
                        '\s*[-]?\s*(plataforma\s+)?[a-z][0-9][0-9]?$', '')
                    = regexp_replace(
                        lower(trim(split_part(ref."Nome", '::', 1))),
                        '\s*[-]?\s*(plataforma\s+)?[a-z][0-9][0-9]?$', '')
                WHERE ref."Id" IN ({ids}) AND {ativa}
                  AND (p."Nome" LIKE '%::%' OR ref."Nome" LIKE '%::%'
                    OR p."Nome" ~* '(plataforma\s+)?[a-z][0-9][0-9]?$'
                    OR ref."Nome" ~* '(plataforma\s+)?[a-z][0-9][0-9]?$')
                LIMIT 5000;
                """;
            var linhas = await db.Database
                .SqlQueryRaw<ParadaVizinhaLinha>(sql).ToListAsync(ct);
            linhas.AddRange(await db.Database
                .SqlQueryRaw<ParadaVizinhaLinha>(sqlEstacao)
                .ToListAsync(ct));
            resultado.AddRange(linhas
                .Where(x => DistanciaMetros(x.Latitude, x.Longitude,
                        x.ReferenciaLatitude, x.ReferenciaLongitude)
                        <= RaioTrocaMetros
                    || MesmaEstacaoParadas(
                        new ParadaProxima
                        {
                            ParadaId = x.ReferenciaId,
                            ParadaPaiId = x.ReferenciaParadaPaiId,
                            Nome = x.ReferenciaNome
                        },
                        new ParadaProxima
                        {
                            ParadaId = x.ParadaId,
                            ParadaPaiId = x.ParadaPaiId, Nome = x.Nome
                        }))
                .Select(x => new ParadaVizinha
                {
                    ReferenciaId = x.ReferenciaId, ParadaId = x.ParadaId,
                    ParadaPaiId = x.ParadaPaiId,
                    Nome = x.Nome, Latitude = x.Latitude,
                    Longitude = x.Longitude
                }));
        }
        return resultado
            .DistinctBy(x => (x.ReferenciaId, x.ParadaId)).ToList();
    }

    internal sealed class ParadaVizinhaLinha
    {
        public Guid ReferenciaId { get; set; }
        public Guid ParadaId { get; set; }
        public Guid? ParadaPaiId { get; set; }
        public string Nome { get; set; } = "";
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public string ReferenciaNome { get; set; } = "";
        public Guid? ReferenciaParadaPaiId { get; set; }
        public double ReferenciaLatitude { get; set; }
        public double ReferenciaLongitude { get; set; }
    }

    // Ocorrencias ativas nas paradas vizinhas, para selecionar os
    // padroes do meio sem ler a rede inteira.
    private async Task<List<OcorrenciaTroca>> OcorrenciasDasParadasAsync(
        Guid[] paradaIds, CancellationToken ct) =>
        await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => paradaIds.Contains(x.ParadaId)
                && x.PadraoVersao.PadraoOperacional.VersaoAtualId == x.PadraoVersaoId)
            .OrderBy(x => x.PadraoVersaoId).ThenBy(x => x.Ordem)
            .Take(LimiteOcorrenciasTroca * 2)
            .Select(x => new OcorrenciaTroca(
                new OcorrenciaCandidata(
                    x.PadraoVersaoId,
                    x.PadraoVersao.PadraoOperacional.Sentido.LinhaId,
                    x.PadraoVersao.PadraoOperacional.Sentido.Linha.ModalId,
                    x.PadraoVersao.PadraoOperacional.Sentido.Linha.Codigo,
                    x.PadraoVersao.PadraoOperacional.Sentido.Linha.Nome,
                    x.PadraoVersao.PadraoOperacional.Sentido.Nome,
                    x.PadraoVersao.PadraoOperacional.SentidoId,
                    x.ParadaId, x.Ordem, x.PosicaoTracado,
                    x.DistanciaAcumuladaMetros,
                    x.PadraoVersao.PadraoOperacional.Sentido.Linha.Modal.Nome),
                x.Parada.Nome, x.Parada.Localizacao.Y, x.Parada.Localizacao.X,
                x.Parada.ParadaPaiId))
            .ToListAsync(ct);

    // Pontos de troca que servem de referencia para descobrir a
    // perna do meio: melhores entradas de cada linha/sentido pela
    // heuristica tempo parcial + reta restante, para a linha longa
    // (BRT da Zona Oeste ao terminal) nao ser expulsa por dezenas
    // de paradas de onibus perto da origem.
    internal static Guid[] SelecionarReferenciasTroca(
        IReadOnlyList<EntradaTroca> entradas, bool primeiraPerna,
        (double Latitude, double Longitude, string Nome) outroPonto,
        IReadOnlyList<LinhaEspecificada>? linhasPrioritarias = null)
    {
        double Heuristica(EntradaTroca x)
        {
            var parada = primeiraPerna
                ? x.Perna.ParadaDesembarque : x.Perna.ParadaEmbarque;
            return x.TempoParcial
                + DistanciaMetros(parada.Latitude, parada.Longitude,
                    outroPonto.Latitude, outroPonto.Longitude) / 650
                - BonusLinhaPreferidaMinutos
                    * (LinhaPrioritaria(x.Perna.Embarque, linhasPrioritarias) ? 1 : 0);
        }
        return entradas
            .GroupBy(x => (x.Perna.Embarque.LinhaId, x.Perna.Embarque.SentidoId))
            .SelectMany(g => g.OrderBy(Heuristica)
                .Take(LimiteReferenciasPorLinha))
            .OrderBy(Heuristica)
            .Select(x => primeiraPerna
                ? x.Perna.ParadaDesembarque.ParadaId
                : x.Perna.ParadaEmbarque.ParadaId)
            .Distinct().Take(LimiteReferenciasTroca).ToArray();
    }

    // Padroes do meio a partir das ocorrencias nas paradas
    // vizinhas dos dois lados: serve vizinha da primeira troca e
    // vizinha da segunda, na ordem, com viagem minima. Selecao com
    // cota por modal, no maximo duas variantes por linha/sentido e
    // linha prioritaria na frente, igual aos padroes das pontas.
    internal static Guid[] SelecionarPadroesMeio(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        IReadOnlyList<OcorrenciaTroca> ocorrenciasVizinhas,
        IReadOnlySet<Guid> paradasLadoA, IReadOnlySet<Guid> paradasLadoB,
        IReadOnlySet<Guid> padroesDasPontas,
        IReadOnlySet<string>? modaisPermitidos = null,
        IReadOnlyList<LinhaEspecificada>? linhasPrioritarias = null)
    {
        var pertoDaReta = PertoDaReta(origem, destino);
        var candidatos = new List<(OcorrenciaCandidata Ocorrencia, double Pontuacao)>();
        foreach (var padrao in ocorrenciasVizinhas
            .Where(x => !padroesDasPontas.Contains(x.Ocorrencia.PadraoVersaoId)
                && (modaisPermitidos is null
                    || modaisPermitidos.Contains(ModalChave(x.Ocorrencia.ModalNome)))
                && pertoDaReta(x.Latitude, x.Longitude))
            .GroupBy(x => x.Ocorrencia.PadraoVersaoId))
        {
            var ladoA = padrao.Where(x => paradasLadoA.Contains(x.Ocorrencia.ParadaId)).ToArray();
            var ladoB = padrao.Where(x => paradasLadoB.Contains(x.Ocorrencia.ParadaId)).ToArray();
            var melhor = double.PositiveInfinity;
            foreach (var embarque in ladoA)
            foreach (var desembarque in ladoB)
            {
                if (desembarque.Ocorrencia.Ordem <= embarque.Ocorrencia.Ordem
                    || desembarque.Ocorrencia.ParadaId == embarque.Ocorrencia.ParadaId)
                    continue;
                var distancia = DistanciaViagem(embarque.Ocorrencia,
                    desembarque.Ocorrencia, ParadaDaTroca(embarque),
                    ParadaDaTroca(desembarque));
                if (distancia < DistanciaMinimaPernaMetros) continue;
                // Tempo da perna mais as retas que faltam dos dois
                // lados: perna curta longe do destino nao vence a
                // perna longa que atravessa a cidade.
                var pontuacao = distancia
                        / VelocidadeModal(ModalChave(embarque.Ocorrencia.ModalNome))
                    + DistanciaMetros(origem.Latitude, origem.Longitude,
                        desembarque.Latitude, desembarque.Longitude) / 650
                    + DistanciaMetros(embarque.Latitude, embarque.Longitude,
                        destino.Latitude, destino.Longitude) / 650;
                if (pontuacao < melhor) melhor = pontuacao;
            }
            if (double.IsFinite(melhor))
                candidatos.Add((padrao.First().Ocorrencia, melhor));
        }
        var ordenados = candidatos
            .OrderBy(x => LinhaPrioritaria(x.Ocorrencia, linhasPrioritarias) ? 0 : 1)
            .ThenBy(x => x.Pontuacao)
            .ThenBy(x => x.Ocorrencia.LinhaCodigo, StringComparer.Ordinal)
            .ToArray();
        var resultado = new List<Guid>();
        var variantesPorLinha = new Dictionary<(Guid, Guid), int>();
        bool Aceitar(OcorrenciaCandidata ocorrencia)
        {
            if (resultado.Count >= LimitePadroesMeio
                || resultado.Contains(ocorrencia.PadraoVersaoId)) return false;
            var chave = (ocorrencia.LinhaId, ocorrencia.SentidoId);
            variantesPorLinha.TryGetValue(chave, out var variantes);
            if (variantes >= 2) return false;
            variantesPorLinha[chave] = variantes + 1;
            resultado.Add(ocorrencia.PadraoVersaoId);
            return true;
        }
        var porModal = ordenados
            .GroupBy(x => ModalChave(x.Ocorrencia.ModalNome))
            .Select(g => new Queue<OcorrenciaCandidata>(
                g.Select(x => x.Ocorrencia))).ToArray();
        for (var rodada = 0; rodada < CotaModalPadroes
            && resultado.Count < LimitePadroesMeio; rodada++)
            foreach (var fila in porModal)
            {
                while (fila.Count > 0 && !Aceitar(fila.Dequeue())) { }
                if (resultado.Count >= LimitePadroesMeio) break;
            }
        foreach (var candidato in ordenados)
        {
            if (resultado.Count >= LimitePadroesMeio) break;
            Aceitar(candidato.Ocorrencia);
        }
        return resultado.ToArray();
    }

    // Duas baldeacoes: primeira e ultima pernas prontas como na
    // busca de uma troca, perna do meio dos padroes descobertos.
    // A perna do meio so nasce onde embarca perto de um desembarque
    // da primeira e desembarca perto de um embarque da ultima;
    // depois pareia primeira+meio e fecha com a ultima, sempre por
    // grade geografica e com dominancia entre as etapas.
    internal static IReadOnlyList<CandidataDuasBaldeacoes> CombinarDuasBaldeacoes(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        IReadOnlyDictionary<Guid, (OcorrenciaCandidata Ocorrencia, ParadaProxima Parada)> embarques,
        IReadOnlyDictionary<Guid, (OcorrenciaCandidata Ocorrencia, ParadaProxima Parada)> desembarques,
        IReadOnlyList<OcorrenciaTroca> ocorrenciasA,
        IReadOnlyList<OcorrenciaTroca> ocorrenciasMeio,
        IReadOnlyList<OcorrenciaTroca> ocorrenciasB,
        IReadOnlySet<string>? modaisPermitidos = null,
        string ordenacao = "tempo",
        IReadOnlyList<LinhaEspecificada>? linhasPrioritarias = null,
        IReadOnlyList<LinhaEspecificada>? linhasForcadas = null)
    {
        var entradasA = EntradasPrimeiraPerna(origem, destino, embarques,
            ocorrenciasA, modaisPermitidos, linhasPrioritarias);
        var entradasB = EntradasUltimaPerna(origem, destino, desembarques,
            ocorrenciasB, modaisPermitidos, linhasPrioritarias);
        if (entradasA.Count == 0 || entradasB.Count == 0
            || ocorrenciasMeio.Count == 0) return [];
        var pertoDaReta = PertoDaReta(origem, destino);
        bool ModalOk(OcorrenciaCandidata x) => modaisPermitidos is null
            || modaisPermitidos.Contains(ModalChave(x.ModalNome));

        // Paradas do meio que podem embarcar (perto de desembarque
        // da primeira) e desembarcar (perto de embarque da ultima),
        // ou na mesma estacao de BRT de um desses pontos, alem do
        // raio de troca.
        var paradasA = entradasA
            .GroupBy(x => x.Perna.ParadaDesembarque.ParadaId)
            .Select(g => (Parada: g.First().Perna.ParadaDesembarque,
                Brt: g.Any(x => ModalChave(
                    x.Perna.Embarque.ModalNome) == "brt"))).ToArray();
        var paradasB = entradasB
            .GroupBy(x => x.Perna.ParadaEmbarque.ParadaId)
            .Select(g => (Parada: g.First().Perna.ParadaEmbarque,
                Brt: g.Any(x => ModalChave(
                    x.Perna.Embarque.ModalNome) == "brt"))).ToArray();
        var gradeA = GradeParadas(paradasA,
            x => (x.Parada.Latitude, x.Parada.Longitude));
        var gradeB = GradeParadas(paradasB,
            x => (x.Parada.Latitude, x.Parada.Longitude));
        var estacoesA = IndiceEstacoes(paradasA, x => x.Parada,
            x => x.Brt);
        var estacoesB = IndiceEstacoes(paradasB, x => x.Parada,
            x => x.Brt);
        bool PertoDeAlguma(
            Dictionary<(long, long), List<(ParadaProxima Parada, bool Brt)>> grade,
            Dictionary<string, List<(ParadaProxima Parada, bool Brt)>> estacoes,
            OcorrenciaTroca ocorrencia)
        {
            if (VizinhosGrade(grade, ocorrencia.Latitude,
                    ocorrencia.Longitude).Any(x =>
                    DistanciaMetros(ocorrencia.Latitude,
                        ocorrencia.Longitude, x.Parada.Latitude,
                        x.Parada.Longitude) <= RaioTrocaMetros))
                return true;
            return ModalChave(ocorrencia.Ocorrencia.ModalNome) == "brt"
                && ChavesEstacao(ParadaDaTroca(ocorrencia))
                    .Any(estacoes.ContainsKey);
        }

        var pernasMeio = new List<EntradaTroca>();
        foreach (var padrao in ocorrenciasMeio
            .Where(x => ModalOk(x.Ocorrencia)
                && pertoDaReta(x.Latitude, x.Longitude))
            .GroupBy(x => x.Ocorrencia.PadraoVersaoId))
        {
            var ocorrencias = padrao
                .GroupBy(x => x.Ocorrencia.ParadaId)
                .Select(g => g.OrderBy(x => x.Ocorrencia.Ordem).First())
                .OrderBy(x => x.Ocorrencia.Ordem).ToArray();
            var embarquesMeio = ocorrencias.Where(x =>
                PertoDeAlguma(gradeA, estacoesA, x)).ToArray();
            var desembarquesMeio = ocorrencias.Where(x =>
                PertoDeAlguma(gradeB, estacoesB, x)).ToArray();
            foreach (var embarque in embarquesMeio)
            foreach (var desembarque in desembarquesMeio)
            {
                if (desembarque.Ocorrencia.Ordem <= embarque.Ocorrencia.Ordem
                    || desembarque.Ocorrencia.ParadaId == embarque.Ocorrencia.ParadaId)
                    continue;
                var paradaEmbarque = ParadaDaTroca(embarque);
                var paradaDesembarque = ParadaDaTroca(desembarque);
                var distancia = DistanciaViagem(embarque.Ocorrencia,
                    desembarque.Ocorrencia, paradaEmbarque, paradaDesembarque);
                if (distancia < DistanciaMinimaPernaMetros) continue;
                pernasMeio.Add(new(new(embarque.Ocorrencia,
                        desembarque.Ocorrencia, paradaEmbarque,
                        paradaDesembarque, distancia),
                    EsperaModal(ModalChave(embarque.Ocorrencia.ModalNome))
                        + distancia / VelocidadeModal(
                            ModalChave(embarque.Ocorrencia.ModalNome))));
            }
        }
        if (pernasMeio.Count == 0) return [];
        // Dominancia do meio: mesmo embarque+desembarque+linha, so
        // a variante mais rapida; teto pela heuristica de travessia.
        pernasMeio = pernasMeio
            .GroupBy(x => (x.Perna.ParadaEmbarque.ParadaId,
                x.Perna.ParadaDesembarque.ParadaId,
                x.Perna.Embarque.LinhaId, x.Perna.Embarque.SentidoId))
            .Select(g => g.OrderBy(x => x.TempoParcial).First())
            .OrderBy(x => x.TempoParcial
                + DistanciaMetros(origem.Latitude, origem.Longitude,
                    x.Perna.ParadaDesembarque.Latitude,
                    x.Perna.ParadaDesembarque.Longitude) / 650
                + DistanciaMetros(x.Perna.ParadaEmbarque.Latitude,
                    x.Perna.ParadaEmbarque.Longitude,
                    destino.Latitude, destino.Longitude) / 650
                - BonusLinhaPreferidaMinutos
                    * (LinhaPrioritaria(x.Perna.Embarque, linhasPrioritarias) ? 1 : 0))
            .Take(LimiteEntradasTroca).ToList();

        // Primeira + meio: parcial pronta ate o desembarque do meio.
        var meioPorParada = pernasMeio
            .GroupBy(x => x.Perna.ParadaEmbarque.ParadaId)
            .Select(g => (Parada: g.First().Perna.ParadaEmbarque, Entradas: g.ToArray()))
            .ToArray();
        var gradeMeio = GradeParadas(meioPorParada,
            x => (x.Parada.Latitude, x.Parada.Longitude));
        var estacoesMeio = IndiceEstacoes(meioPorParada, x => x.Parada,
            x => x.Entradas.Any(e =>
                ModalChave(e.Perna.Embarque.ModalNome) == "brt"));
        var parciais = new List<(
            PernaCandidata Primeira, PernaCandidata Segunda,
            double DistanciaTroca1, double TempoParcial)>();
        foreach (var grupoA in entradasA.GroupBy(x => x.Perna.ParadaDesembarque.ParadaId))
        {
            var paradaA = grupoA.First().Perna.ParadaDesembarque;
            foreach (var (paradaMeio, entradasMeio) in CandidatosTroca(
                gradeMeio, estacoesMeio, paradaA, x => x.Parada))
            {
                foreach (var entradaA in grupoA)
                foreach (var entradaMeio in entradasMeio)
                {
                    if (entradaA.Perna.Embarque.LinhaId
                        == entradaMeio.Perna.Embarque.LinhaId) continue;
                    var distanciaTroca1 = DistanciaTroca(
                        entradaA.Perna, entradaMeio.Perna);
                    if (distanciaTroca1 > RaioTrocaMetros) continue;
                    // Com linhas forcadas, parcial que ja nao pode
                    // cumprir a ordem com uma perna restante nao
                    // ocupa o teto de parciais.
                    if (linhasForcadas is { Count: > 0 }
                        && ContarForcadasAtendidas(
                            [entradaA.Perna, entradaMeio.Perna], linhasForcadas)
                            < linhasForcadas.Count - 1) continue;
                    parciais.Add((entradaA.Perna, entradaMeio.Perna,
                        distanciaTroca1,
                        entradaA.TempoParcial
                            + PenalidadeTroca(entradaA.Perna,
                                entradaMeio.Perna)
                            + TempoCaminhada(distanciaTroca1)
                            + entradaMeio.TempoParcial));
                }
            }
        }
        if (parciais.Count == 0) return [];
        parciais = parciais
            .GroupBy(x => (x.Segunda.ParadaDesembarque.ParadaId,
                x.Primeira.Embarque.LinhaId, x.Primeira.Embarque.SentidoId,
                x.Segunda.Embarque.LinhaId, x.Segunda.Embarque.SentidoId))
            .Select(g => g.OrderBy(x => x.TempoParcial).First())
            .OrderBy(x => x.TempoParcial
                + DistanciaMetros(x.Segunda.ParadaDesembarque.Latitude,
                    x.Segunda.ParadaDesembarque.Longitude,
                    destino.Latitude, destino.Longitude) / 650
                - BonusLinhaPreferidaMinutos * PernasPrioritarias(
                    [x.Primeira, x.Segunda], linhasPrioritarias))
            .Take(LimiteParciaisDuasBaldeacoes).ToList();

        // Fecha com a ultima perna por grade, como na uma troca.
        var ultimasPorParada = entradasB
            .GroupBy(x => x.Perna.ParadaEmbarque.ParadaId)
            .Select(g => (Parada: g.First().Perna.ParadaEmbarque,
                Entradas: g.ToArray()))
            .ToArray();
        var gradeUltimas = GradeParadas(ultimasPorParada,
            x => (x.Parada.Latitude, x.Parada.Longitude));
        var estacoesUltimas = IndiceEstacoes(ultimasPorParada,
            x => x.Parada,
            x => x.Entradas.Any(e =>
                ModalChave(e.Perna.Embarque.ModalNome) == "brt"));
        var melhores = new Dictionary<
            (Guid, Guid, Guid, Guid, Guid, Guid), CandidataDuasBaldeacoes>();
        foreach (var grupo in parciais.GroupBy(
            x => x.Segunda.ParadaDesembarque.ParadaId))
        {
            var paradaMeio = grupo.First().Segunda.ParadaDesembarque;
            foreach (var (paradaB, entradasDaParada) in CandidatosTroca(
                gradeUltimas, estacoesUltimas, paradaMeio, x => x.Parada))
            {
                foreach (var parcial in grupo)
                foreach (var entradaB in entradasDaParada)
                {
                    var terceira = entradaB.Perna;
                    // Linha repetida em qualquer perna e volta a toa.
                    if (terceira.Embarque.LinhaId == parcial.Primeira.Embarque.LinhaId
                        || terceira.Embarque.LinhaId == parcial.Segunda.Embarque.LinhaId)
                        continue;
                    var distanciaTroca2 = DistanciaTroca(
                        parcial.Segunda, terceira);
                    if (distanciaTroca2 > RaioTrocaMetros) continue;
                    var tempo = parcial.TempoParcial
                        + PenalidadeTroca(parcial.Segunda, terceira)
                        + TempoCaminhada(distanciaTroca2)
                        + entradaB.TempoParcial;
                    var candidata = new CandidataDuasBaldeacoes(
                        parcial.Primeira, parcial.Segunda, terceira,
                        parcial.DistanciaTroca1, distanciaTroca2, tempo);
                    var chave = (parcial.Primeira.Embarque.LinhaId,
                        parcial.Primeira.Embarque.SentidoId,
                        parcial.Segunda.Embarque.LinhaId,
                        parcial.Segunda.Embarque.SentidoId,
                        terceira.Embarque.LinhaId,
                        terceira.Embarque.SentidoId);
                    if (melhores.TryGetValue(chave, out var atual)
                        && CriterioDuasBaldeacoes(atual, ordenacao, linhasPrioritarias)
                            <= CriterioDuasBaldeacoes(candidata, ordenacao, linhasPrioritarias))
                        continue;
                    melhores[chave] = candidata;
                }
            }
        }
        return melhores.Values
            .OrderBy(x => CriterioDuasBaldeacoes(x, ordenacao, linhasPrioritarias))
            .ThenBy(x => x.TempoTotalMinutos)
            .ThenBy(x => x.Primeira.Embarque.LinhaCodigo, StringComparer.Ordinal)
            .ThenBy(x => x.Segunda.Embarque.LinhaCodigo, StringComparer.Ordinal)
            .ThenBy(x => x.Terceira.Embarque.LinhaCodigo, StringComparer.Ordinal)
            .LimitarPoolEquivalentes(PoolDuasBaldeacoes, x =>
                ChaveEstrutura([x.Primeira, x.Segunda, x.Terceira]))
            .ToArray();
    }

    internal static double CriterioDuasBaldeacoes(
        CandidataDuasBaldeacoes x, string ordenacao,
        IReadOnlyList<LinhaEspecificada>? linhasPrioritarias = null) =>
        ordenacao == "caminhada"
            ? x.Primeira.ParadaEmbarque.DistanciaMetros
                + x.DistanciaTroca1Metros + x.DistanciaTroca2Metros
                + x.Terceira.ParadaDesembarque.DistanciaMetros
            : x.TempoTotalMinutos - BonusLinhaPreferidaMinutos
                * PernasPrioritarias([x.Primeira, x.Segunda, x.Terceira],
                    linhasPrioritarias);

    // Casamento de linha pedida com perna: codigo normalizado
    // igual e modal igual quando o pedido traz prefixo. Com
    // prefixo, "metro:1" tambem casa codigo guardado como
    // "Linha 1"/"M1" (letras + numero pedido).
    internal static bool LinhaCasa(
        LinhaEspecificada pedida, OcorrenciaCandidata ocorrencia) =>
        LinhaCasa(pedida, ocorrencia.ModalNome, ocorrencia.LinhaCodigo);

    internal static bool LinhaCasa(
        LinhaEspecificada pedida, string modalNome, string linhaCodigo)
    {
        if (pedida.Modal is not null
            && pedida.Modal != ModalChave(modalNome)) return false;
        var codigo = NormalizarCodigoLinha(linhaCodigo);
        if (codigo == pedida.Codigo) return true;
        return pedida.Modal is not null
            && codigo.Length > pedida.Codigo.Length
            && codigo.EndsWith(pedida.Codigo, StringComparison.Ordinal)
            && codigo[..^pedida.Codigo.Length].All(char.IsLetter);
    }

    internal static string NormalizarCodigoLinha(string? codigo) =>
        new((codigo ?? "").Trim().ToUpperInvariant()
            .Where(char.IsLetterOrDigit).ToArray());

    internal static bool LinhaPrioritaria(
        OcorrenciaCandidata ocorrencia,
        IReadOnlyList<LinhaEspecificada>? linhas) =>
        linhas is { Count: > 0 } && linhas.Any(x => LinhaCasa(x, ocorrencia));

    internal static int PernasPrioritarias(
        IReadOnlyList<PernaCandidata> pernas,
        IReadOnlyList<LinhaEspecificada>? linhas) =>
        linhas is { Count: > 0 }
            ? pernas.Count(perna => LinhaPrioritaria(perna.Embarque, linhas))
            : 0;

    // Quantas linhas forcadas as pernas cumprem, na ordem, cada
    // uma consumindo uma perna distinta.
    internal static int ContarForcadasAtendidas(
        IReadOnlyList<PernaCandidata> pernas,
        IReadOnlyList<LinhaEspecificada> forcadas)
    {
        var atendidas = 0;
        foreach (var perna in pernas)
            if (atendidas < forcadas.Count
                && LinhaCasa(forcadas[atendidas], perna.Embarque))
                atendidas++;
        return atendidas;
    }

    internal static bool CumpreForcadas(
        IReadOnlyList<PernaCandidata> pernas,
        IReadOnlyList<LinhaEspecificada> forcadas) =>
        ContarForcadasAtendidas(pernas, forcadas) == forcadas.Count;

}
