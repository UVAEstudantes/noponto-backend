using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.Rotas;

namespace NoPonto.Application.Rotas;

// Rotas de onibus em sombra para o adm: direta e com uma baldeacao,
// misturadas e ordenadas pelo tempo total estimado. Usa so a versao
// atual de cada padrao (mesma regra da leitura V2), paradas proximas
// via PostGIS com limite duro e tempos estimados rotulados: caminhada
// em linha reta com fator de correcao, espera assumida por embarque,
// penalidade fixa de troca e viagem pela distancia acumulada do
// padrao dividida pela velocidade tipica. Sem tempo real, sem
// frequencia e sem grafo em memoria: a baldeacao parte dos padroes
// que servem origem e destino (com teto), le as ocorrencias desses
// padroes uma vez de cada lado e pareia paradas de troca iguais ou
// proximas por grade geografica, sem combinatoria aberta. Geometria,
// paradas e tarifa so sao lidas para as rotas devolvidas.
public sealed class RotaDiretaService(TransporteDbContext db)
{
    internal const double RaioPadraoMetros = 800;
    internal const double RaioMaximoMetros = 2000;
    internal const int LimiteParadasCandidatas = 40;
    internal const int LimiteRotas = 5;
    // Tetos da baldeacao para o servidor fraco: padroes por lado,
    // ocorrencias lidas por lado e entradas de troca avaliadas.
    internal const int LimitePadroesBaldeacao = 40;
    internal const int LimiteOcorrenciasTroca = 12000;
    internal const int LimiteEntradasTroca = 8000;
    // Troca a pe so entre paradas bem proximas; perna curta demais
    // nao e viagem, e ruido de parada vizinha.
    internal const double RaioTrocaMetros = 300;
    internal const double DistanciaMinimaPernaMetros = 200;
    // 4,8 km/h a pe; 18 km/h de velocidade tipica do onibus urbano.
    internal const double CaminhadaMetrosPorMinuto = 80;
    internal const double OnibusMetrosPorMinuto = 300;
    internal const double FatorCaminhadaLinhaReta = 1.25;
    internal const double EsperaAssumidaMinutos = 7.5;
    internal const double PenalidadeTrocaMinutos = 5;

    internal sealed class ParadaProxima
    {
        public Guid ParadaId { get; set; }
        public string Nome { get; set; } = "";
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public double DistanciaMetros { get; set; }
    }

    internal sealed record OcorrenciaCandidata(
        Guid PadraoVersaoId, Guid LinhaId, Guid ModalId, string LinhaCodigo,
        string LinhaNome, string SentidoNome, Guid SentidoId, Guid ParadaId,
        int Ordem, double PosicaoTracado, double DistanciaAcumuladaMetros);

    internal sealed record Candidata(
        OcorrenciaCandidata Embarque, OcorrenciaCandidata Desembarque,
        ParadaProxima ParadaEmbarque, ParadaProxima ParadaDesembarque,
        double DistanciaViagemMetros, double TempoTotalMinutos);

    // Ocorrencia de um padrao da baldeacao com a parada dela: e o
    // material de onde saem os pontos de troca dos dois lados.
    internal sealed record OcorrenciaTroca(
        OcorrenciaCandidata Ocorrencia, string ParadaNome,
        double Latitude, double Longitude);

    internal sealed record PernaCandidata(
        OcorrenciaCandidata Embarque, OcorrenciaCandidata Desembarque,
        ParadaProxima ParadaEmbarque, ParadaProxima ParadaDesembarque,
        double DistanciaViagemMetros);

    internal sealed record CandidataBaldeacao(
        PernaCandidata Primeira, PernaCandidata Segunda,
        double DistanciaTrocaMetros, double TempoTotalMinutos);

    private sealed record Trecho(
        Guid PadraoVersaoId, double PosicaoInicio, double PosicaoFim,
        int OrdemInicio, int OrdemFim);

    public async Task<RotasDiretaResposta> CalcularAsync(
        RotaDiretaRequest? pedido, CancellationToken ct)
    {
        var (origem, destino, raio) = Validar(pedido);
        var paradasOrigem = await ParadasProximasAsync(origem, raio, ct);
        if (paradasOrigem.Count == 0)
            return new([], "Nenhuma parada de ônibus perto da origem dentro do raio de caminhada.");
        var paradasDestino = await ParadasProximasAsync(destino, raio, ct);
        if (paradasDestino.Count == 0)
            return new([], "Nenhuma parada de ônibus perto do destino dentro do raio de caminhada.");

        var ids = paradasOrigem.Select(x => x.ParadaId)
            .Concat(paradasDestino.Select(x => x.ParadaId)).Distinct().ToArray();
        var ocorrencias = await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => ids.Contains(x.ParadaId)
                && x.PadraoVersao.PadraoOperacional.VersaoAtualId == x.PadraoVersaoId
                && x.PadraoVersao.PadraoOperacional.Sentido.Linha.Modal.Nome == "Ônibus")
            .Select(x => new OcorrenciaCandidata(
                x.PadraoVersaoId,
                x.PadraoVersao.PadraoOperacional.Sentido.LinhaId,
                x.PadraoVersao.PadraoOperacional.Sentido.Linha.ModalId,
                x.PadraoVersao.PadraoOperacional.Sentido.Linha.Codigo,
                x.PadraoVersao.PadraoOperacional.Sentido.Linha.Nome,
                x.PadraoVersao.PadraoOperacional.Sentido.Nome,
                x.PadraoVersao.PadraoOperacional.SentidoId,
                x.ParadaId, x.Ordem, x.PosicaoTracado,
                x.DistanciaAcumuladaMetros))
            .ToListAsync(ct);

        var diretas = Combinar(paradasOrigem, paradasDestino, ocorrencias);
        var baldeacoes = await BaldeacoesAsync(origem, destino,
            paradasOrigem, paradasDestino, ocorrencias, ct);
        if (diretas.Count == 0 && baldeacoes.Count == 0)
            return new([], "Nenhuma linha de ônibus direta nem combinação com uma baldeação liga as paradas próximas da origem às do destino neste sentido.");

        // Direta e baldeacao disputam as mesmas vagas pelo tempo
        // total; a penalidade e a segunda espera ja estao no tempo
        // da baldeacao, entao a comparacao e honesta.
        var escolhidas = diretas
            .Select(x => (Tempo: x.TempoTotalMinutos, Direta: (Candidata?)x,
                Baldeacao: (CandidataBaldeacao?)null))
            .Concat(baldeacoes.Select(x => (Tempo: x.TempoTotalMinutos,
                Direta: (Candidata?)null, Baldeacao: (CandidataBaldeacao?)x)))
            .OrderBy(x => x.Tempo)
            .ThenBy(x => x.Baldeacao is null ? 0 : 1)
            .Take(LimiteRotas).ToArray();

        var trechos = escolhidas.SelectMany(x => x.Direta is not null
            ? new[] { TrechoDe(x.Direta.Embarque, x.Direta.Desembarque) }
            : new[]
            {
                TrechoDe(x.Baldeacao!.Primeira.Embarque, x.Baldeacao.Primeira.Desembarque),
                TrechoDe(x.Baldeacao.Segunda.Embarque, x.Baldeacao.Segunda.Desembarque)
            }).Distinct().ToArray();
        var geometrias = await GeometriasAsync(trechos, ct);
        var tarifas = await TarifasAsync(escolhidas.SelectMany(x =>
            x.Direta is not null
                ? new[] { x.Direta.Embarque }
                : new[] { x.Baldeacao!.Primeira.Embarque, x.Baldeacao.Segunda.Embarque }), ct);

        var rotas = new List<RotaDiretaResposta>();
        foreach (var escolhida in escolhidas)
        {
            if (escolhida.Direta is { } direta)
            {
                rotas.Add(MontarRota(origem, destino, direta,
                    geometrias.GetValueOrDefault(
                        TrechoDe(direta.Embarque, direta.Desembarque)),
                    tarifas.GetValueOrDefault(direta.Embarque.LinhaId),
                    await ParadasDoTrechoAsync(direta.Embarque.PadraoVersaoId,
                        direta.Embarque.Ordem, direta.Desembarque.Ordem, ct)));
                continue;
            }
            var baldeacao = escolhida.Baldeacao!;
            rotas.Add(MontarRotaBaldeacao(origem, destino, baldeacao,
                geometrias.GetValueOrDefault(TrechoDe(
                    baldeacao.Primeira.Embarque, baldeacao.Primeira.Desembarque)),
                geometrias.GetValueOrDefault(TrechoDe(
                    baldeacao.Segunda.Embarque, baldeacao.Segunda.Desembarque)),
                tarifas.GetValueOrDefault(baldeacao.Primeira.Embarque.LinhaId),
                tarifas.GetValueOrDefault(baldeacao.Segunda.Embarque.LinhaId),
                await ParadasDoTrechoAsync(baldeacao.Primeira.Embarque.PadraoVersaoId,
                    baldeacao.Primeira.Embarque.Ordem,
                    baldeacao.Primeira.Desembarque.Ordem, ct),
                await ParadasDoTrechoAsync(baldeacao.Segunda.Embarque.PadraoVersaoId,
                    baldeacao.Segunda.Embarque.Ordem,
                    baldeacao.Segunda.Desembarque.Ordem, ct)));
        }
        return new(rotas, null);
    }

    private static Trecho TrechoDe(
        OcorrenciaCandidata embarque, OcorrenciaCandidata desembarque) => new(
        embarque.PadraoVersaoId, embarque.PosicaoTracado,
        desembarque.PosicaoTracado, embarque.Ordem, desembarque.Ordem);

    // Melhor combinacao por linha e sentido: variantes de padrao da
    // mesma linha nao viram alternativas repetidas na tela.
    internal static IReadOnlyList<Candidata> Combinar(
        IReadOnlyList<ParadaProxima> paradasOrigem,
        IReadOnlyList<ParadaProxima> paradasDestino,
        IReadOnlyList<OcorrenciaCandidata> ocorrencias)
    {
        var origemPorParada = paradasOrigem.ToDictionary(x => x.ParadaId);
        var destinoPorParada = paradasDestino.ToDictionary(x => x.ParadaId);
        var candidatas = new List<Candidata>();
        foreach (var padrao in ocorrencias.GroupBy(x => x.PadraoVersaoId))
        {
            var embarques = padrao.Where(x => origemPorParada.ContainsKey(x.ParadaId));
            var desembarques = padrao.Where(x => destinoPorParada.ContainsKey(x.ParadaId)).ToArray();
            foreach (var embarque in embarques)
            foreach (var desembarque in desembarques)
            {
                if (desembarque.Ordem <= embarque.Ordem
                    || desembarque.ParadaId == embarque.ParadaId) continue;
                var paradaEmbarque = origemPorParada[embarque.ParadaId];
                var paradaDesembarque = destinoPorParada[desembarque.ParadaId];
                var distanciaViagem = DistanciaViagem(embarque, desembarque,
                    paradaEmbarque, paradaDesembarque);
                var tempo = TempoCaminhada(paradaEmbarque.DistanciaMetros)
                    + EsperaAssumidaMinutos
                    + distanciaViagem / OnibusMetrosPorMinuto
                    + TempoCaminhada(paradaDesembarque.DistanciaMetros);
                candidatas.Add(new(embarque, desembarque, paradaEmbarque,
                    paradaDesembarque, distanciaViagem, tempo));
            }
        }
        return candidatas
            .GroupBy(x => (x.Embarque.LinhaId, x.Embarque.SentidoId))
            .Select(g => g.OrderBy(x => x.TempoTotalMinutos)
                .ThenBy(x => x.Embarque.LinhaCodigo, StringComparer.Ordinal).First())
            .OrderBy(x => x.TempoTotalMinutos)
            .ThenBy(x => x.Embarque.LinhaCodigo, StringComparer.Ordinal)
            .Take(LimiteRotas).ToArray();
    }

    // Padroes que podem ser a primeira ou a segunda perna: melhor
    // embarque/desembarque de cada padrao nas paradas proximas, no
    // maximo duas variantes por linha e sentido, com teto por lado
    // ordenado pela caminhada. Quem embarca longe demais fica fora
    // da baldeacao (a direta continua usando todas as paradas).
    internal static IReadOnlyDictionary<Guid, (OcorrenciaCandidata Ocorrencia, ParadaProxima Parada)>
        PadroesDoLado(
            IReadOnlyList<ParadaProxima> paradas,
            IReadOnlyList<OcorrenciaCandidata> ocorrencias)
    {
        var paradaPorId = paradas.ToDictionary(x => x.ParadaId);
        var melhores = ocorrencias
            .Where(x => paradaPorId.ContainsKey(x.ParadaId))
            .GroupBy(x => x.PadraoVersaoId)
            .Select(g => g.OrderBy(x => paradaPorId[x.ParadaId].DistanciaMetros)
                .ThenBy(x => x.Ordem).First())
            .OrderBy(x => paradaPorId[x.ParadaId].DistanciaMetros)
            .ThenBy(x => x.LinhaCodigo, StringComparer.Ordinal);
        var resultado = new Dictionary<Guid, (OcorrenciaCandidata, ParadaProxima)>();
        var variantesPorLinha = new Dictionary<(Guid, Guid), int>();
        foreach (var ocorrencia in melhores)
        {
            var chave = (ocorrencia.LinhaId, ocorrencia.SentidoId);
            variantesPorLinha.TryGetValue(chave, out var variantes);
            if (variantes >= 2) continue;
            variantesPorLinha[chave] = variantes + 1;
            resultado[ocorrencia.PadraoVersaoId] =
                (ocorrencia, paradaPorId[ocorrencia.ParadaId]);
            if (resultado.Count >= LimitePadroesBaldeacao) break;
        }
        return resultado;
    }

    private async Task<IReadOnlyList<CandidataBaldeacao>> BaldeacoesAsync(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        IReadOnlyList<ParadaProxima> paradasOrigem,
        IReadOnlyList<ParadaProxima> paradasDestino,
        IReadOnlyList<OcorrenciaCandidata> ocorrencias, CancellationToken ct)
    {
        var embarques = PadroesDoLado(paradasOrigem, ocorrencias);
        var desembarques = PadroesDoLado(paradasDestino, ocorrencias);
        if (embarques.Count == 0 || desembarques.Count == 0) return [];
        var ocorrenciasA = await OcorrenciasDosPadroesAsync(
            embarques.Keys.ToArray(), ct);
        var ocorrenciasB = await OcorrenciasDosPadroesAsync(
            desembarques.Keys.ToArray(), ct);
        return CombinarBaldeacao(origem, destino, embarques, desembarques,
            ocorrenciasA, ocorrenciasB);
    }

    private async Task<List<OcorrenciaTroca>> OcorrenciasDosPadroesAsync(
        Guid[] padraoVersaoIds, CancellationToken ct) =>
        await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => padraoVersaoIds.Contains(x.PadraoVersaoId))
            .OrderBy(x => x.PadraoVersaoId).ThenBy(x => x.Ordem)
            .Take(LimiteOcorrenciasTroca)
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
                    x.DistanciaAcumuladaMetros),
                x.Parada.Nome, x.Parada.Localizacao.Y, x.Parada.Localizacao.X))
            .ToListAsync(ct);

    // Uma entrada de troca: a perna pronta de um lado, com o tempo
    // parcial dela (sem a outra perna nem a troca).
    private sealed record EntradaTroca(PernaCandidata Perna, double TempoParcial);

    internal static IReadOnlyList<CandidataBaldeacao> CombinarBaldeacao(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        IReadOnlyDictionary<Guid, (OcorrenciaCandidata Ocorrencia, ParadaProxima Parada)> embarques,
        IReadOnlyDictionary<Guid, (OcorrenciaCandidata Ocorrencia, ParadaProxima Parada)> desembarques,
        IReadOnlyList<OcorrenciaTroca> ocorrenciasA,
        IReadOnlyList<OcorrenciaTroca> ocorrenciasB)
    {
        // Troca longe demais da reta origem-destino e desvio, nao
        // baldeacao: corta antes de parear.
        var limiteDesvio = DistanciaMetros(origem.Latitude, origem.Longitude,
            destino.Latitude, destino.Longitude) * 1.3 + 2000;
        bool PertoDaReta(double latitude, double longitude) =>
            DistanciaMetros(origem.Latitude, origem.Longitude, latitude, longitude)
                <= limiteDesvio
            && DistanciaMetros(destino.Latitude, destino.Longitude, latitude, longitude)
                <= limiteDesvio;

        var entradasA = new List<EntradaTroca>();
        foreach (var troca in ocorrenciasA
            .GroupBy(x => (x.Ocorrencia.PadraoVersaoId, x.Ocorrencia.ParadaId))
            .Select(g => g.OrderBy(x => x.Ocorrencia.Ordem).First()))
        {
            if (!embarques.TryGetValue(troca.Ocorrencia.PadraoVersaoId, out var embarque)
                || troca.Ocorrencia.Ordem <= embarque.Ocorrencia.Ordem
                || troca.Ocorrencia.ParadaId == embarque.Ocorrencia.ParadaId
                || !PertoDaReta(troca.Latitude, troca.Longitude)) continue;
            var paradaTroca = ParadaDaTroca(troca);
            var distancia = DistanciaViagem(embarque.Ocorrencia, troca.Ocorrencia,
                embarque.Parada, paradaTroca);
            if (distancia < DistanciaMinimaPernaMetros) continue;
            entradasA.Add(new(new(embarque.Ocorrencia, troca.Ocorrencia,
                    embarque.Parada, paradaTroca, distancia),
                TempoCaminhada(embarque.Parada.DistanciaMetros)
                    + EsperaAssumidaMinutos
                    + distancia / OnibusMetrosPorMinuto));
        }
        var entradasB = new List<EntradaTroca>();
        foreach (var troca in ocorrenciasB
            .GroupBy(x => (x.Ocorrencia.PadraoVersaoId, x.Ocorrencia.ParadaId))
            .Select(g => g.OrderByDescending(x => x.Ocorrencia.Ordem).First()))
        {
            if (!desembarques.TryGetValue(troca.Ocorrencia.PadraoVersaoId, out var desembarque)
                || troca.Ocorrencia.Ordem >= desembarque.Ocorrencia.Ordem
                || troca.Ocorrencia.ParadaId == desembarque.Ocorrencia.ParadaId
                || !PertoDaReta(troca.Latitude, troca.Longitude)) continue;
            var paradaTroca = ParadaDaTroca(troca);
            var distancia = DistanciaViagem(troca.Ocorrencia, desembarque.Ocorrencia,
                paradaTroca, desembarque.Parada);
            if (distancia < DistanciaMinimaPernaMetros) continue;
            entradasB.Add(new(new(troca.Ocorrencia, desembarque.Ocorrencia,
                    paradaTroca, desembarque.Parada, distancia),
                EsperaAssumidaMinutos
                    + distancia / OnibusMetrosPorMinuto
                    + TempoCaminhada(desembarque.Parada.DistanciaMetros)));
        }
        if (entradasA.Count == 0 || entradasB.Count == 0) return [];
        entradasA = entradasA.OrderBy(x => x.TempoParcial)
            .Take(LimiteEntradasTroca).ToList();
        entradasB = entradasB.OrderBy(x => x.TempoParcial)
            .Take(LimiteEntradasTroca).ToList();

        // Pareia paradas, nao entradas: grade de celulas do tamanho
        // do raio de troca, olhando a celula e as vizinhas. So
        // paradas iguais ou a ate RaioTrocaMetros viram combinacao
        // de entradas, entao o custo nao explode no Centro denso.
        var paradasB = entradasB
            .GroupBy(x => x.Perna.ParadaEmbarque.ParadaId)
            .Select(g => (Parada: g.First().Perna.ParadaEmbarque, Entradas: g.ToArray()))
            .ToArray();
        const double celula = 0.003;
        (long, long) Celula(double latitude, double longitude) =>
            ((long)Math.Floor(latitude / celula), (long)Math.Floor(longitude / celula));
        var grade = new Dictionary<(long, long), List<int>>();
        for (var i = 0; i < paradasB.Length; i++)
        {
            var chave = Celula(paradasB[i].Parada.Latitude, paradasB[i].Parada.Longitude);
            if (!grade.TryGetValue(chave, out var lista)) grade[chave] = lista = [];
            lista.Add(i);
        }

        var melhores = new Dictionary<(Guid, Guid, Guid, Guid), CandidataBaldeacao>();
        foreach (var grupoA in entradasA.GroupBy(x => x.Perna.ParadaDesembarque.ParadaId))
        {
            var paradaA = grupoA.First().Perna.ParadaDesembarque;
            var (celulaLat, celulaLng) = Celula(paradaA.Latitude, paradaA.Longitude);
            for (var dLat = -1; dLat <= 1; dLat++)
            for (var dLng = -1; dLng <= 1; dLng++)
            {
                if (!grade.TryGetValue((celulaLat + dLat, celulaLng + dLng), out var indices))
                    continue;
                foreach (var indice in indices)
                {
                    var paradaB = paradasB[indice].Parada;
                    var distanciaTroca = paradaA.ParadaId == paradaB.ParadaId
                        ? 0
                        : DistanciaMetros(paradaA.Latitude, paradaA.Longitude,
                            paradaB.Latitude, paradaB.Longitude);
                    if (distanciaTroca > RaioTrocaMetros) continue;
                    foreach (var entradaA in grupoA)
                    foreach (var entradaB in paradasB[indice].Entradas)
                    {
                        var primeira = entradaA.Perna;
                        var segunda = entradaB.Perna;
                        // Mesma linha dos dois lados e direta disfarcada
                        // (ou troca a toa): nao entra.
                        if (primeira.Embarque.LinhaId == segunda.Embarque.LinhaId)
                            continue;
                        var tempo = entradaA.TempoParcial
                            + PenalidadeTrocaMinutos
                            + TempoCaminhada(distanciaTroca)
                            + entradaB.TempoParcial;
                        var chave = (primeira.Embarque.LinhaId, primeira.Embarque.SentidoId,
                            segunda.Embarque.LinhaId, segunda.Embarque.SentidoId);
                        if (melhores.TryGetValue(chave, out var atual)
                            && atual.TempoTotalMinutos <= tempo) continue;
                        melhores[chave] = new(primeira, segunda, distanciaTroca, tempo);
                    }
                }
            }
        }
        return melhores.Values
            .OrderBy(x => x.TempoTotalMinutos)
            .ThenBy(x => x.Primeira.Embarque.LinhaCodigo, StringComparer.Ordinal)
            .ThenBy(x => x.Segunda.Embarque.LinhaCodigo, StringComparer.Ordinal)
            .Take(LimiteRotas).ToArray();
    }

    private static ParadaProxima ParadaDaTroca(OcorrenciaTroca troca) => new()
    {
        ParadaId = troca.Ocorrencia.ParadaId, Nome = troca.ParadaNome,
        Latitude = troca.Latitude, Longitude = troca.Longitude,
        DistanciaMetros = 0
    };

    // Distancia acumulada do padrao e a fonte; se ela vier zerada ou
    // menor que a linha reta entre as paradas, o dado esta suspeito e
    // a estimativa cai para a linha reta com folga, sem fingir precisao.
    internal static double DistanciaViagem(
        OcorrenciaCandidata embarque, OcorrenciaCandidata desembarque,
        ParadaProxima paradaEmbarque, ParadaProxima paradaDesembarque)
    {
        var reta = DistanciaMetros(paradaEmbarque.Latitude, paradaEmbarque.Longitude,
            paradaDesembarque.Latitude, paradaDesembarque.Longitude);
        var acumulada = desembarque.DistanciaAcumuladaMetros
            - embarque.DistanciaAcumuladaMetros;
        return acumulada >= reta * 0.7 && acumulada > 0 ? acumulada : reta * 1.2;
    }

    internal static double TempoCaminhada(double distanciaLinhaRetaMetros) =>
        distanciaLinhaRetaMetros * FatorCaminhadaLinhaReta / CaminhadaMetrosPorMinuto;

    private static ParadaRotaResposta RespostaParada(
        ParadaProxima parada, OcorrenciaCandidata ocorrencia) => new(
        parada.ParadaId, parada.Nome, parada.Latitude, parada.Longitude,
        ocorrencia.Ordem);

    private static PernaRotaResposta MontarPerna(
        PernaCandidata perna, double[][]? geometria, decimal? tarifa,
        IReadOnlyList<ParadaRotaResposta>? paradas)
    {
        var embarque = perna.ParadaEmbarque;
        var desembarque = perna.ParadaDesembarque;
        var viagem = geometria is { Length: >= 2 }
            ? geometria
            : [[embarque.Latitude, embarque.Longitude],
               [desembarque.Latitude, desembarque.Longitude]];
        return new(perna.Embarque.LinhaCodigo, perna.Embarque.LinhaNome,
            perna.Embarque.SentidoNome, "onibus",
            RespostaParada(embarque, perna.Embarque),
            RespostaParada(desembarque, perna.Desembarque),
            Arredondar(perna.DistanciaViagemMetros / OnibusMetrosPorMinuto),
            Arredondar(perna.DistanciaViagemMetros), tarifa,
            paradas ?? [], viagem);
    }

    private static EtapaRotaResposta EtapaCaminhada(
        string descricao, ParadaProxima de, ParadaProxima para,
        double distanciaLinhaRetaMetros) => new(
        "caminhada", descricao,
        Arredondar(TempoCaminhada(distanciaLinhaRetaMetros)),
        Arredondar(distanciaLinhaRetaMetros * FatorCaminhadaLinhaReta),
        [[de.Latitude, de.Longitude], [para.Latitude, para.Longitude]]);

    private static EtapaRotaResposta EtapaEspera(ParadaProxima parada) => new(
        "espera",
        $"Espera assumida de {EsperaAssumidaMinutos:0.#} min em {parada.Nome} (sem frequência nem tempo real nesta medição).",
        Arredondar(EsperaAssumidaMinutos), 0,
        [[parada.Latitude, parada.Longitude]]);

    private static EtapaRotaResposta EtapaViagem(PernaRotaResposta perna) => new(
        "viagem",
        $"Ônibus {perna.LinhaCodigo} sentido {perna.SentidoNome}, de {perna.Embarque.Nome} até {perna.Desembarque.Nome}. Tempo estimado pela velocidade típica de 18 km/h.",
        perna.TempoViagemMinutos, perna.DistanciaViagemMetros, perna.Geometria);

    internal static RotaDiretaResposta MontarRota(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        Candidata candidata, double[][]? geometriaViagem, decimal? tarifa,
        IReadOnlyList<ParadaRotaResposta>? paradas = null)
    {
        var pernaCandidata = new PernaCandidata(candidata.Embarque,
            candidata.Desembarque, candidata.ParadaEmbarque,
            candidata.ParadaDesembarque, candidata.DistanciaViagemMetros);
        var perna = MontarPerna(pernaCandidata, geometriaViagem, tarifa, paradas);
        var origemParada = new ParadaProxima
        {
            Nome = origem.Nome, Latitude = origem.Latitude, Longitude = origem.Longitude
        };
        var destinoParada = new ParadaProxima
        {
            Nome = destino.Nome, Latitude = destino.Latitude, Longitude = destino.Longitude
        };
        var etapas = new[]
        {
            EtapaCaminhada(
                $"Caminhada estimada de {origem.Nome} até {candidata.ParadaEmbarque.Nome} (linha reta, sem caminho real).",
                origemParada, candidata.ParadaEmbarque,
                candidata.ParadaEmbarque.DistanciaMetros),
            EtapaEspera(candidata.ParadaEmbarque),
            EtapaViagem(perna),
            EtapaCaminhada(
                $"Caminhada estimada de {candidata.ParadaDesembarque.Nome} até {destino.Nome} (linha reta, sem caminho real).",
                candidata.ParadaDesembarque, destinoParada,
                candidata.ParadaDesembarque.DistanciaMetros)
        };
        var caminhadaMetros = (candidata.ParadaEmbarque.DistanciaMetros
            + candidata.ParadaDesembarque.DistanciaMetros) * FatorCaminhadaLinhaReta;
        return new RotaDiretaResposta(
            candidata.Embarque.LinhaCodigo, candidata.Embarque.LinhaNome,
            candidata.Embarque.SentidoNome, "onibus",
            Arredondar(candidata.TempoTotalMinutos),
            Arredondar(TempoCaminhada(candidata.ParadaEmbarque.DistanciaMetros)
                + TempoCaminhada(candidata.ParadaDesembarque.DistanciaMetros)),
            Arredondar(EsperaAssumidaMinutos), perna.TempoViagemMinutos,
            Arredondar(caminhadaMetros), tarifa,
            perna.Embarque, perna.Desembarque,
            etapas,
            etapas.SelectMany(x => x.Geometria).ToArray(),
            paradas ?? [],
            "direta", [perna], null);
    }

    internal static RotaDiretaResposta MontarRotaBaldeacao(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        CandidataBaldeacao candidata,
        double[][]? geometriaPrimeira, double[][]? geometriaSegunda,
        decimal? tarifaPrimeira, decimal? tarifaSegunda,
        IReadOnlyList<ParadaRotaResposta>? paradasPrimeira = null,
        IReadOnlyList<ParadaRotaResposta>? paradasSegunda = null)
    {
        var primeira = MontarPerna(candidata.Primeira, geometriaPrimeira,
            tarifaPrimeira, paradasPrimeira);
        var segunda = MontarPerna(candidata.Segunda, geometriaSegunda,
            tarifaSegunda, paradasSegunda);
        var paradaTrocaA = candidata.Primeira.ParadaDesembarque;
        var paradaTrocaB = candidata.Segunda.ParadaEmbarque;
        var mesmaParada = paradaTrocaA.ParadaId == paradaTrocaB.ParadaId;
        var caminhadaTrocaMetros = candidata.DistanciaTrocaMetros
            * FatorCaminhadaLinhaReta;
        var tempoCaminhadaTroca = TempoCaminhada(candidata.DistanciaTrocaMetros);
        var troca = new TrocaRotaResposta(
            primeira.Desembarque, segunda.Embarque, mesmaParada,
            Arredondar(caminhadaTrocaMetros), Arredondar(tempoCaminhadaTroca),
            Arredondar(EsperaAssumidaMinutos), Arredondar(PenalidadeTrocaMinutos));
        var etapaTroca = new EtapaRotaResposta("baldeacao",
            mesmaParada
                ? $"Baldeação em {paradaTrocaA.Nome}: desça do ônibus {primeira.LinhaCodigo} e embarque no {segunda.LinhaCodigo} na mesma parada. Penalidade de troca de {PenalidadeTrocaMinutos:0.#} min, além da espera assumida."
                : $"Baldeação com caminhada estimada de {caminhadaTrocaMetros:0} m (linha reta, sem caminho real) de {paradaTrocaA.Nome} até {paradaTrocaB.Nome}: desça do ônibus {primeira.LinhaCodigo} e embarque no {segunda.LinhaCodigo}. Penalidade de troca de {PenalidadeTrocaMinutos:0.#} min, além da espera assumida.",
            Arredondar(PenalidadeTrocaMinutos + tempoCaminhadaTroca),
            Arredondar(caminhadaTrocaMetros),
            mesmaParada
                ? [[paradaTrocaA.Latitude, paradaTrocaA.Longitude]]
                : [[paradaTrocaA.Latitude, paradaTrocaA.Longitude],
                   [paradaTrocaB.Latitude, paradaTrocaB.Longitude]]);
        var origemParada = new ParadaProxima
        {
            Nome = origem.Nome, Latitude = origem.Latitude, Longitude = origem.Longitude
        };
        var destinoParada = new ParadaProxima
        {
            Nome = destino.Nome, Latitude = destino.Latitude, Longitude = destino.Longitude
        };
        var etapas = new[]
        {
            EtapaCaminhada(
                $"Caminhada estimada de {origem.Nome} até {candidata.Primeira.ParadaEmbarque.Nome} (linha reta, sem caminho real).",
                origemParada, candidata.Primeira.ParadaEmbarque,
                candidata.Primeira.ParadaEmbarque.DistanciaMetros),
            EtapaEspera(candidata.Primeira.ParadaEmbarque),
            EtapaViagem(primeira),
            etapaTroca,
            EtapaEspera(paradaTrocaB),
            EtapaViagem(segunda),
            EtapaCaminhada(
                $"Caminhada estimada de {candidata.Segunda.ParadaDesembarque.Nome} até {destino.Nome} (linha reta, sem caminho real).",
                candidata.Segunda.ParadaDesembarque, destinoParada,
                candidata.Segunda.ParadaDesembarque.DistanciaMetros)
        };
        var caminhadaMetros = (candidata.Primeira.ParadaEmbarque.DistanciaMetros
            + candidata.DistanciaTrocaMetros
            + candidata.Segunda.ParadaDesembarque.DistanciaMetros)
            * FatorCaminhadaLinhaReta;
        var paradas = (paradasPrimeira ?? [])
            .Concat((paradasSegunda ?? []).SkipWhile((parada, indice) =>
                indice == 0 && mesmaParada
                && paradasPrimeira is { Count: > 0 }
                && paradasPrimeira[^1].ParadaId == parada.ParadaId))
            .ToArray();
        return new RotaDiretaResposta(
            $"{primeira.LinhaCodigo} + {segunda.LinhaCodigo}",
            $"{primeira.LinhaNome} + {segunda.LinhaNome}",
            $"{primeira.SentidoNome} + {segunda.SentidoNome}", "onibus",
            Arredondar(candidata.TempoTotalMinutos),
            Arredondar(TempoCaminhada(candidata.Primeira.ParadaEmbarque.DistanciaMetros)
                + tempoCaminhadaTroca
                + TempoCaminhada(candidata.Segunda.ParadaDesembarque.DistanciaMetros)),
            Arredondar(EsperaAssumidaMinutos * 2),
            Arredondar(primeira.TempoViagemMinutos + segunda.TempoViagemMinutos),
            Arredondar(caminhadaMetros),
            tarifaPrimeira is not null && tarifaSegunda is not null
                ? tarifaPrimeira + tarifaSegunda
                : null,
            primeira.Embarque, segunda.Desembarque,
            etapas,
            etapas.SelectMany(x => x.Geometria).ToArray(),
            paradas,
            "baldeacao", [primeira, segunda], troca);
    }

    // Recorta a geometria do padrao entre as fracoes de posicao do
    // embarque e do desembarque. Fracao invalida ou geometria curta
    // devolve null e quem chama usa as paradas como geometria.
    internal static double[][]? RecortarGeometria(
        IReadOnlyList<(double Latitude, double Longitude)> coordenadas,
        double fracaoInicio, double fracaoFim)
    {
        if (coordenadas.Count < 2 || fracaoInicio < 0 || fracaoFim > 1
            || fracaoFim <= fracaoInicio) return null;
        var acumuladas = new double[coordenadas.Count];
        for (var i = 1; i < coordenadas.Count; i++)
            acumuladas[i] = acumuladas[i - 1] + DistanciaMetros(
                coordenadas[i - 1].Latitude, coordenadas[i - 1].Longitude,
                coordenadas[i].Latitude, coordenadas[i].Longitude);
        var total = acumuladas[^1];
        if (total <= 0) return null;
        var inicio = fracaoInicio * total;
        var fim = fracaoFim * total;
        var pontos = new List<double[]> { Interpolar(coordenadas, acumuladas, inicio) };
        for (var i = 0; i < coordenadas.Count; i++)
            if (acumuladas[i] > inicio && acumuladas[i] < fim)
                pontos.Add([coordenadas[i].Latitude, coordenadas[i].Longitude]);
        pontos.Add(Interpolar(coordenadas, acumuladas, fim));
        return pontos.Count >= 2 ? pontos.ToArray() : null;
    }

    private static double[] Interpolar(
        IReadOnlyList<(double Latitude, double Longitude)> coordenadas,
        double[] acumuladas, double distancia)
    {
        for (var i = 1; i < coordenadas.Count; i++)
        {
            if (acumuladas[i] < distancia) continue;
            var trecho = acumuladas[i] - acumuladas[i - 1];
            var fracao = trecho <= 0 ? 0 : (distancia - acumuladas[i - 1]) / trecho;
            return [
                coordenadas[i - 1].Latitude
                    + (coordenadas[i].Latitude - coordenadas[i - 1].Latitude) * fracao,
                coordenadas[i - 1].Longitude
                    + (coordenadas[i].Longitude - coordenadas[i - 1].Longitude) * fracao];
        }
        var ultimo = coordenadas[^1];
        return [ultimo.Latitude, ultimo.Longitude];
    }

    internal static double DistanciaMetros(
        double latitude1, double longitude1, double latitude2, double longitude2)
    {
        const double raioTerra = 6_371_008.8;
        var p1 = latitude1 * Math.PI / 180;
        var p2 = latitude2 * Math.PI / 180;
        var dp = (latitude2 - latitude1) * Math.PI / 180;
        var dl = (longitude2 - longitude1) * Math.PI / 180;
        var a = Math.Sin(dp / 2) * Math.Sin(dp / 2)
            + Math.Cos(p1) * Math.Cos(p2) * Math.Sin(dl / 2) * Math.Sin(dl / 2);
        return 2 * raioTerra * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    private async Task<List<ParadaProxima>> ParadasProximasAsync(
        (double Latitude, double Longitude, string Nome) lugar, double raio,
        CancellationToken ct)
    {
        // Mesmo ST_DWithin geography das paradas proximas existentes,
        // restrito a paradas com ocorrencia ativa de onibus para o
        // limite nao ser gasto com parada de outro modal.
        FormattableString sql = $@"
SELECT p.""Id"" AS ""ParadaId"", p.""Nome"" AS ""Nome"",
    ST_Y(p.""Localizacao"") AS ""Latitude"",
    ST_X(p.""Localizacao"") AS ""Longitude"",
    ST_Distance(p.""Localizacao""::geography,
        ST_SetSRID(ST_MakePoint({lugar.Longitude}, {lugar.Latitude}), 4326)::geography)
        AS ""DistanciaMetros""
FROM ""Paradas"" p
WHERE ST_DWithin(p.""Localizacao""::geography,
        ST_SetSRID(ST_MakePoint({lugar.Longitude}, {lugar.Latitude}), 4326)::geography,
        {raio})
  AND EXISTS (SELECT 1 FROM ""OcorrenciasParadasPadroes"" o
      JOIN ""PadroesVersoes"" v ON v.""Id"" = o.""PadraoVersaoId""
      JOIN ""PadroesOperacionais"" po ON po.""Id"" = v.""PadraoOperacionalId""
          AND po.""VersaoAtualId"" = v.""Id""
      JOIN ""Sentidos"" s ON s.""Id"" = po.""SentidoId""
      JOIN ""Linhas"" l ON l.""Id"" = s.""LinhaId""
      JOIN ""Modais"" m ON m.""Id"" = l.""ModalId""
      WHERE o.""ParadaId"" = p.""Id"" AND m.""Nome"" = 'Ônibus')
ORDER BY ""DistanciaMetros""
LIMIT {LimiteParadasCandidatas};";
        return await db.Database.SqlQuery<ParadaProxima>(sql).ToListAsync(ct);
    }

    // Paradas do trecho escolhido, na ordem: bolinhas no mapa e
    // contagem honesta de quantas paradas a viagem passa.
    private async Task<IReadOnlyList<ParadaRotaResposta>> ParadasDoTrechoAsync(
        Guid padraoVersaoId, int ordemInicio, int ordemFim, CancellationToken ct) =>
        await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => x.PadraoVersaoId == padraoVersaoId
                && x.Ordem >= ordemInicio && x.Ordem <= ordemFim)
            .OrderBy(x => x.Ordem)
            .Select(x => new ParadaRotaResposta(
                x.ParadaId, x.Parada.Nome,
                x.Parada.Localizacao.Y, x.Parada.Localizacao.X, x.Ordem))
            .Take(300)
            .ToListAsync(ct);

    private async Task<Dictionary<Trecho, double[][]>> GeometriasAsync(
        IReadOnlyList<Trecho> trechos, CancellationToken ct)
    {
        var ids = trechos.Select(x => x.PadraoVersaoId).Distinct().ToArray();
        var versoes = await db.PadroesVersoes.AsNoTracking()
            .Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.Geometria }).ToListAsync(ct);
        var coordenadas = versoes.ToDictionary(x => x.Id,
            x => x.Geometria.Coordinates
                .Select(c => (Latitude: c.Y, Longitude: c.X)).ToArray());
        var resultado = new Dictionary<Trecho, double[][]>();
        foreach (var trecho in trechos)
        {
            var recorte = coordenadas.TryGetValue(trecho.PadraoVersaoId, out var pontos)
                ? RecortarGeometria(pontos, trecho.PosicaoInicio, trecho.PosicaoFim)
                : null;
            if (recorte is not null)
            {
                resultado[trecho] = recorte;
                continue;
            }
            // Sem recorte confiavel, a geometria da viagem e a sequencia
            // de paradas entre embarque e desembarque.
            var paradas = await db.OcorrenciasParadasPadroes.AsNoTracking()
                .Where(x => x.PadraoVersaoId == trecho.PadraoVersaoId
                    && x.Ordem >= trecho.OrdemInicio && x.Ordem <= trecho.OrdemFim)
                .OrderBy(x => x.Ordem)
                .Select(x => new { x.Parada.Localizacao })
                .ToListAsync(ct);
            if (paradas.Count >= 2)
                resultado[trecho] = paradas
                    .Select(x => new[] { x.Localizacao.Y, x.Localizacao.X }).ToArray();
        }
        return resultado;
    }

    private async Task<Dictionary<Guid, decimal?>> TarifasAsync(
        IEnumerable<OcorrenciaCandidata> embarques, CancellationToken ct)
    {
        var lista = embarques.DistinctBy(x => x.LinhaId).ToArray();
        var linhaIds = lista.Select(x => x.LinhaId).ToArray();
        var modalIds = lista.Select(x => x.ModalId).Distinct().ToArray();
        var tarifas = await db.Tarifas.AsNoTracking()
            .Where(x => (x.LinhaId != null && linhaIds.Contains(x.LinhaId.Value))
                || (x.ModalId != null && modalIds.Contains(x.ModalId.Value)))
            .Select(x => new { x.LinhaId, x.ModalId, x.Valor }).ToListAsync(ct);
        return lista.ToDictionary(x => x.LinhaId, x =>
            (decimal?)(tarifas.FirstOrDefault(t => t.LinhaId == x.LinhaId)?.Valor
                ?? tarifas.FirstOrDefault(t => t.ModalId == x.ModalId)?.Valor));
    }

    private static ((double Latitude, double Longitude, string Nome) Origem,
        (double Latitude, double Longitude, string Nome) Destino, double Raio)
        Validar(RotaDiretaRequest? pedido)
    {
        if (pedido?.Origem is null || pedido.Destino is null)
            throw new ArgumentException("Informe origem e destino com latitude e longitude.");
        var raio = pedido.RaioCaminhadaMetros ?? RaioPadraoMetros;
        if (!double.IsFinite(raio) || raio <= 0 || raio > RaioMaximoMetros)
            throw new ArgumentException(
                $"raioCaminhadaMetros deve ser maior que 0 e no máximo {RaioMaximoMetros:0}.");
        return (ValidarLugar(pedido.Origem, "origem"),
            ValidarLugar(pedido.Destino, "destino"), raio);
    }

    private static (double Latitude, double Longitude, string Nome) ValidarLugar(
        LugarRotaRequest lugar, string campo)
    {
        if (lugar.Latitude is not { } latitude || lugar.Longitude is not { } longitude
            || !double.IsFinite(latitude) || !double.IsFinite(longitude)
            || latitude is < -90 or > 90 || longitude is < -180 or > 180)
            throw new ArgumentException($"{campo} precisa de latitude e longitude válidas.");
        var nome = string.IsNullOrWhiteSpace(lugar.Nome) ? campo : lugar.Nome.Trim();
        if (nome.Length > 120) nome = nome[..120];
        return (latitude, longitude, nome);
    }

    private static double Arredondar(double valor) => Math.Round(valor, 1);
}
