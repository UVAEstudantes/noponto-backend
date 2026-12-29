using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.Rotas;

namespace NoPonto.Application.Rotas;

// Rotas multimodais em sombra para o adm: direta e com uma
// baldeacao, com filtro de modais, ordenacao escolhida (tempo,
// caminhada, valor ou trocas) e selecao diversa por assinatura
// modal para combo onibus+trem nao sumir atras de onibus+onibus. Usa so a versao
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
    internal const int LimiteParadasCandidatas = 100;
    internal const int LimiteRotasPadrao = 10;
    internal const int LimiteRotasMaximo = 12;
    // Pool antes da selecao diversa: maior que a resposta para a
    // assinatura modal rara (onibus+trem, brt+metro) ter chance de
    // entrar mesmo perdendo no tempo para varias onibus+onibus.
    internal const int PoolDiretas = 30;
    internal const int PoolBaldeacoes = 100;
    // Tetos da baldeacao para o servidor fraco: padroes por lado
    // (com cota por modal, para trem/metro/brt/vlt/barca nao serem
    // expulsos por onibus), ocorrencias lidas por lado e entradas
    // de troca avaliadas.
    internal const int LimitePadroesBaldeacao = 70;
    internal const int CotaModalPadroes = 12;
    internal const int LimiteOcorrenciasTroca = 30000;
    internal const int LimiteEntradasTroca = 8000;
    // Troca a pe entre paradas proximas (estacao de trem/metro e
    // ponto de onibus nem sempre sao vizinhos); perna curta demais
    // nao e viagem, e ruido de parada vizinha.
    internal const double RaioTrocaMetros = 500;
    internal const double DistanciaMinimaPernaMetros = 200;
    // 4,8 km/h a pe; 18 km/h de velocidade tipica do onibus urbano.
    internal const double CaminhadaMetrosPorMinuto = 80;
    internal const double OnibusMetrosPorMinuto = 300;
    internal const double FatorCaminhadaLinhaReta = 1.25;
    internal const double EsperaAssumidaMinutos = 7.5;
    internal const double PenalidadeTrocaMinutos = 5;

    // Caches limitados: padrao/versao muda raramente e a rota e
    // estimativa, entao poucos minutos nao mudam a qualidade; o teto
    // protege a memoria do servidor fraco.
    private static readonly ConcurrentDictionary<string, (DateTimeOffset Expira, RotasDiretaResposta Resposta)> CacheRotas = new();
    private static readonly ConcurrentDictionary<Guid, (DateTimeOffset Expira, List<OcorrenciaTroca> Itens)> CacheOcorrencias = new();
    private static readonly ConcurrentDictionary<Guid, (DateTimeOffset Expira, (double Latitude, double Longitude)[] Pontos)> CacheGeometrias = new();

    internal static string ModalChave(string? nome)
    {
        var n = (nome ?? "").ToLowerInvariant();
        if (n.Contains("brt")) return "brt";
        if (n.Contains("vlt")) return "vlt";
        if (n.Contains("metr")) return "metro";
        if (n.Contains("trem")) return "trem";
        if (n.Contains("barca")) return "barca";
        return "onibus";
    }
    internal static string ModalRotulo(string chave) => chave switch
    {
        "brt" => "BRT", "vlt" => "VLT", "metro" => "Metrô",
        "trem" => "Trem", "barca" => "Barca", _ => "Ônibus"
    };
    // Velocidade tipica e espera assumida por modal, rotuladas como
    // estimativa: metro/trem/barca nao tem tempo real nesta medicao.
    internal static double VelocidadeModal(string chave) => chave switch
    {
        "brt" => 420, "vlt" => 330, "metro" => 580,
        "trem" => 650, "barca" => 420, _ => OnibusMetrosPorMinuto
    };
    internal static double EsperaModal(string chave) => chave switch
    {
        "brt" => 5, "vlt" => 6, "metro" => 5,
        "trem" => 12, "barca" => 25, _ => EsperaAssumidaMinutos
    };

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
        int Ordem, double PosicaoTracado, double DistanciaAcumuladaMetros,
        string ModalNome = "Ônibus");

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

    // Opcoes validadas do pedido: modais permitidos (null = todos),
    // ordenacao e limite da resposta.
    internal sealed record OpcoesRotas(
        IReadOnlySet<string>? ModaisPermitidos, string Ordenacao, int Limite);

    internal static readonly string[] ModaisConhecidos =
        ["onibus", "brt", "vlt", "metro", "trem", "barca"];
    internal static readonly string[] OrdenacoesConhecidas =
        ["tempo", "caminhada", "valor", "trocas"];

    // Candidata pronta para a selecao diversa, direta ou baldeacao,
    // com os criterios de ordenacao ja calculados. Assinatura e o
    // modal da direta ("trem") ou o par da baldeacao
    // ("onibus+trem"); tarifa null e desconhecida, nunca zero.
    internal sealed record OpcaoRota(
        Candidata? Direta, CandidataBaldeacao? Baldeacao, string Assinatura,
        double TempoTotalMinutos, double CaminhadaMetros, int Trocas,
        decimal? Tarifa, string LinhaCodigo);

    private sealed record Trecho(
        Guid PadraoVersaoId, double PosicaoInicio, double PosicaoFim,
        int OrdemInicio, int OrdemFim);

    public async Task<RotasDiretaResposta> CalcularAsync(
        RotaDiretaRequest? pedido, CancellationToken ct)
    {
        var (origem, destino, raio, opcoes) = Validar(pedido);
        var modaisCache = opcoes.ModaisPermitidos is null
            ? "todos"
            : string.Join("+", opcoes.ModaisPermitidos.OrderBy(x => x, StringComparer.Ordinal));
        var chaveCache = $"{origem.Latitude:F4},{origem.Longitude:F4}>{destino.Latitude:F4},{destino.Longitude:F4}@{raio:0}|{modaisCache}|{opcoes.Ordenacao}|{opcoes.Limite}";
        if (CacheRotas.TryGetValue(chaveCache, out var emCache)
            && emCache.Expira > DateTimeOffset.UtcNow)
            return emCache.Resposta;
        var resposta = await CalcularSemCacheAsync(origem, destino, raio, opcoes, ct);
        if (CacheRotas.Count > 256) CacheRotas.Clear();
        CacheRotas[chaveCache] = (DateTimeOffset.UtcNow.AddMinutes(5), resposta);
        return resposta;
    }

    private async Task<RotasDiretaResposta> CalcularSemCacheAsync(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        double raio, OpcoesRotas opcoes, CancellationToken ct)
    {
        var paradasOrigem = await ParadasProximasAsync(origem, raio, ct);
        if (paradasOrigem.Count == 0)
            return new([], "Nenhuma parada perto da origem dentro do raio de caminhada.");
        var paradasDestino = await ParadasProximasAsync(destino, raio, ct);
        if (paradasDestino.Count == 0)
            return new([], "Nenhuma parada perto do destino dentro do raio de caminhada.");

        var ids = paradasOrigem.Select(x => x.ParadaId)
            .Concat(paradasDestino.Select(x => x.ParadaId)).Distinct().ToArray();
        var ocorrencias = await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => ids.Contains(x.ParadaId)
                && x.PadraoVersao.PadraoOperacional.VersaoAtualId == x.PadraoVersaoId)
            .Select(x => new OcorrenciaCandidata(
                x.PadraoVersaoId,
                x.PadraoVersao.PadraoOperacional.Sentido.LinhaId,
                x.PadraoVersao.PadraoOperacional.Sentido.Linha.ModalId,
                x.PadraoVersao.PadraoOperacional.Sentido.Linha.Codigo,
                x.PadraoVersao.PadraoOperacional.Sentido.Linha.Nome,
                x.PadraoVersao.PadraoOperacional.Sentido.Nome,
                x.PadraoVersao.PadraoOperacional.SentidoId,
                x.ParadaId, x.Ordem, x.PosicaoTracado,
                x.DistanciaAcumuladaMetros,
                x.PadraoVersao.PadraoOperacional.Sentido.Linha.Modal.Nome))
            .ToListAsync(ct);
        if (opcoes.ModaisPermitidos is { } permitidos)
            ocorrencias = ocorrencias
                .Where(x => permitidos.Contains(ModalChave(x.ModalNome))).ToList();

        var diretas = Combinar(paradasOrigem, paradasDestino, ocorrencias,
            opcoes.ModaisPermitidos, opcoes.Ordenacao);
        // Sem poda por tempo: mesmo com direta rapida, a baldeacao
        // de outro modal pode ser a opcao que a pessoa quer ver.
        var baldeacoes = await BaldeacoesAsync(origem, destino,
            paradasOrigem, paradasDestino, ocorrencias, opcoes, ct);
        if (diretas.Count == 0 && baldeacoes.Count == 0)
            return new([], "Nenhuma linha direta nem combinação com uma baldeação liga as paradas próximas da origem às do destino neste sentido, com os modais permitidos.");

        // Tarifa do pool inteiro antes de selecionar: ordenacao por
        // valor precisa dela, e a selecao diversa nao pode depender
        // so das rotas que ja teriam vencido no tempo.
        var tarifas = await TarifasAsync(
            diretas.Select(x => x.Embarque).Concat(baldeacoes.SelectMany(x =>
                new[] { x.Primeira.Embarque, x.Segunda.Embarque })), ct);
        var pool = diretas
            .Select(x => OpcaoDe(x, tarifas.GetValueOrDefault(x.Embarque.LinhaId)))
            .Concat(baldeacoes.Select(x => OpcaoDe(x,
                tarifas.GetValueOrDefault(x.Primeira.Embarque.LinhaId),
                tarifas.GetValueOrDefault(x.Segunda.Embarque.LinhaId))))
            .ToArray();
        var escolhidas = SelecionarDiversas(pool, opcoes.Ordenacao, opcoes.Limite);

        var trechos = escolhidas.SelectMany(x => x.Direta is not null
            ? new[] { TrechoDe(x.Direta.Embarque, x.Direta.Desembarque) }
            : new[]
            {
                TrechoDe(x.Baldeacao!.Primeira.Embarque, x.Baldeacao.Primeira.Desembarque),
                TrechoDe(x.Baldeacao.Segunda.Embarque, x.Baldeacao.Segunda.Desembarque)
            }).Distinct().ToArray();
        var geometrias = await GeometriasAsync(trechos, ct);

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
        IReadOnlyList<OcorrenciaCandidata> ocorrencias,
        IReadOnlySet<string>? modaisPermitidos = null,
        string ordenacao = "tempo")
    {
        var origemPorParada = paradasOrigem.ToDictionary(x => x.ParadaId);
        var destinoPorParada = paradasDestino.ToDictionary(x => x.ParadaId);
        var candidatas = new List<Candidata>();
        foreach (var padrao in ocorrencias
            .Where(x => modaisPermitidos is null
                || modaisPermitidos.Contains(ModalChave(x.ModalNome)))
            .GroupBy(x => x.PadraoVersaoId))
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
                    + EsperaModal(ModalChave(embarque.ModalNome))
                    + distanciaViagem / VelocidadeModal(ModalChave(embarque.ModalNome))
                    + TempoCaminhada(paradaDesembarque.DistanciaMetros);
                candidatas.Add(new(embarque, desembarque, paradaEmbarque,
                    paradaDesembarque, distanciaViagem, tempo));
            }
        }
        // Melhor variante da linha pelo criterio escolhido (valor
        // ainda nao tem tarifa aqui, entao cai no tempo) e pool
        // ordenado pelo mesmo criterio, maior que a resposta.
        double Criterio(Candidata x) => ordenacao == "caminhada"
            ? x.ParadaEmbarque.DistanciaMetros + x.ParadaDesembarque.DistanciaMetros
            : x.TempoTotalMinutos;
        return candidatas
            .GroupBy(x => (x.Embarque.LinhaId, x.Embarque.SentidoId))
            .Select(g => g.OrderBy(Criterio)
                .ThenBy(x => x.TempoTotalMinutos)
                .ThenBy(x => x.Embarque.LinhaCodigo, StringComparer.Ordinal).First())
            .OrderBy(Criterio)
            .ThenBy(x => x.TempoTotalMinutos)
            .ThenBy(x => x.Embarque.LinhaCodigo, StringComparer.Ordinal)
            .Take(PoolDiretas).ToArray();
    }

    // Padroes que podem ser a primeira ou a segunda perna: melhor
    // embarque/desembarque de cada padrao nas paradas proximas, no
    // maximo duas variantes por linha e sentido, cota por modal e
    // teto por lado preenchido pela caminhada. Quem embarca longe
    // da baldeacao (a direta continua usando todas as paradas).
    internal static IReadOnlyDictionary<Guid, (OcorrenciaCandidata Ocorrencia, ParadaProxima Parada)>
        PadroesDoLado(
            IReadOnlyList<ParadaProxima> paradas,
            IReadOnlyList<OcorrenciaCandidata> ocorrencias,
            IReadOnlySet<string>? modaisPermitidos = null)
    {
        var paradaPorId = paradas.ToDictionary(x => x.ParadaId);
        var melhores = ocorrencias
            .Where(x => paradaPorId.ContainsKey(x.ParadaId)
                && (modaisPermitidos is null
                    || modaisPermitidos.Contains(ModalChave(x.ModalNome))))
            .GroupBy(x => x.PadraoVersaoId)
            .Select(g => g.OrderBy(x => paradaPorId[x.ParadaId].DistanciaMetros)
                .ThenBy(x => x.Ordem).First())
            .OrderBy(x => paradaPorId[x.ParadaId].DistanciaMetros)
            .ThenBy(x => x.LinhaCodigo, StringComparer.Ordinal)
            .ToArray();
        var resultado = new Dictionary<Guid, (OcorrenciaCandidata, ParadaProxima)>();
        var variantesPorLinha = new Dictionary<(Guid, Guid), int>();
        bool Aceitar(OcorrenciaCandidata ocorrencia)
        {
            if (resultado.Count >= LimitePadroesBaldeacao
                || resultado.ContainsKey(ocorrencia.PadraoVersaoId)) return false;
            var chave = (ocorrencia.LinhaId, ocorrencia.SentidoId);
            variantesPorLinha.TryGetValue(chave, out var variantes);
            if (variantes >= 2) return false;
            variantesPorLinha[chave] = variantes + 1;
            resultado[ocorrencia.PadraoVersaoId] =
                (ocorrencia, paradaPorId[ocorrencia.ParadaId]);
            return true;
        }
        // Primeira fase com cota: rodizio entre modais, ate
        // CotaModalPadroes de cada um, para a estacao de trem/metro
        // ou o BRT nao ficarem fora porque ha onibus demais perto.
        var porModal = melhores
            .GroupBy(x => ModalChave(x.ModalNome))
            .Select(g => new Queue<OcorrenciaCandidata>(g)).ToArray();
        for (var rodada = 0; rodada < CotaModalPadroes
            && resultado.Count < LimitePadroesBaldeacao; rodada++)
            foreach (var fila in porModal)
            {
                // Variante repetida da mesma linha nao consome a cota
                // do modal: pula ate achar uma aceitavel ou esvaziar.
                while (fila.Count > 0 && !Aceitar(fila.Dequeue())) { }
                if (resultado.Count >= LimitePadroesBaldeacao) break;
            }
        // Segunda fase: preenche o resto pela caminhada, sem cota.
        foreach (var ocorrencia in melhores)
        {
            if (resultado.Count >= LimitePadroesBaldeacao) break;
            Aceitar(ocorrencia);
        }
        return resultado;
    }

    private async Task<IReadOnlyList<CandidataBaldeacao>> BaldeacoesAsync(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        IReadOnlyList<ParadaProxima> paradasOrigem,
        IReadOnlyList<ParadaProxima> paradasDestino,
        IReadOnlyList<OcorrenciaCandidata> ocorrencias, OpcoesRotas opcoes,
        CancellationToken ct)
    {
        var embarques = PadroesDoLado(paradasOrigem, ocorrencias,
            opcoes.ModaisPermitidos);
        var desembarques = PadroesDoLado(paradasDestino, ocorrencias,
            opcoes.ModaisPermitidos);
        if (embarques.Count == 0 || desembarques.Count == 0) return [];
        var ocorrenciasA = await OcorrenciasDosPadroesAsync(
            embarques.Keys.ToArray(), ct);
        var ocorrenciasB = await OcorrenciasDosPadroesAsync(
            desembarques.Keys.ToArray(), ct);
        return CombinarBaldeacao(origem, destino, embarques, desembarques,
            ocorrenciasA, ocorrenciasB, opcoes.ModaisPermitidos,
            opcoes.Ordenacao);
    }

    private async Task<List<OcorrenciaTroca>> OcorrenciasDosPadroesAsync(
        Guid[] padraoVersaoIds, CancellationToken ct)
    {
        var faltantes = padraoVersaoIds.Where(id =>
            !CacheOcorrencias.TryGetValue(id, out var c)
            || c.Expira <= DateTimeOffset.UtcNow).ToArray();
        if (faltantes.Length > 0)
        {
            var lidas = await LerOcorrenciasDosPadroesAsync(faltantes, ct);
            if (CacheOcorrencias.Count > 512) CacheOcorrencias.Clear();
            foreach (var grupo in lidas.GroupBy(x => x.Ocorrencia.PadraoVersaoId))
                CacheOcorrencias[grupo.Key] =
                    (DateTimeOffset.UtcNow.AddMinutes(10), grupo.ToList());
            foreach (var id in faltantes.Where(id => !CacheOcorrencias.ContainsKey(id)))
                CacheOcorrencias[id] = (DateTimeOffset.UtcNow.AddMinutes(10), []);
        }
        return padraoVersaoIds
            .SelectMany(id => CacheOcorrencias[id].Itens).ToList();
    }

    private async Task<List<OcorrenciaTroca>> LerOcorrenciasDosPadroesAsync(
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
                    x.DistanciaAcumuladaMetros,
                    x.PadraoVersao.PadraoOperacional.Sentido.Linha.Modal.Nome),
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
        IReadOnlyList<OcorrenciaTroca> ocorrenciasB,
        IReadOnlySet<string>? modaisPermitidos = null,
        string ordenacao = "tempo")
    {
        bool ModalOk(OcorrenciaCandidata x) => modaisPermitidos is null
            || modaisPermitidos.Contains(ModalChave(x.ModalNome));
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
            if (!ModalOk(troca.Ocorrencia)
                || !embarques.TryGetValue(troca.Ocorrencia.PadraoVersaoId, out var embarque)
                || !ModalOk(embarque.Ocorrencia)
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
                    + EsperaModal(ModalChave(embarque.Ocorrencia.ModalNome))
                    + distancia / VelocidadeModal(ModalChave(embarque.Ocorrencia.ModalNome))));
        }
        var entradasB = new List<EntradaTroca>();
        foreach (var troca in ocorrenciasB
            .GroupBy(x => (x.Ocorrencia.PadraoVersaoId, x.Ocorrencia.ParadaId))
            .Select(g => g.OrderByDescending(x => x.Ocorrencia.Ordem).First()))
        {
            if (!ModalOk(troca.Ocorrencia)
                || !desembarques.TryGetValue(troca.Ocorrencia.PadraoVersaoId, out var desembarque)
                || !ModalOk(desembarque.Ocorrencia)
                || troca.Ocorrencia.Ordem >= desembarque.Ocorrencia.Ordem
                || troca.Ocorrencia.ParadaId == desembarque.Ocorrencia.ParadaId
                || !PertoDaReta(troca.Latitude, troca.Longitude)) continue;
            var paradaTroca = ParadaDaTroca(troca);
            var distancia = DistanciaViagem(troca.Ocorrencia, desembarque.Ocorrencia,
                paradaTroca, desembarque.Parada);
            if (distancia < DistanciaMinimaPernaMetros) continue;
            entradasB.Add(new(new(troca.Ocorrencia, desembarque.Ocorrencia,
                    paradaTroca, desembarque.Parada, distancia),
                EsperaModal(ModalChave(troca.Ocorrencia.ModalNome))
                    + distancia / VelocidadeModal(ModalChave(troca.Ocorrencia.ModalNome))
                    + TempoCaminhada(desembarque.Parada.DistanciaMetros)));
        }
        if (entradasA.Count == 0 || entradasB.Count == 0) return [];
        // Dominancia: mesma parada de troca + linha + sentido, so a
        // entrada de menor tempo parcial pode vencer; as outras sao
        // variantes piores e so explodem o pareamento.
        entradasA = entradasA
            .GroupBy(x => (x.Perna.ParadaDesembarque.ParadaId,
                x.Perna.Embarque.LinhaId, x.Perna.Embarque.SentidoId))
            .Select(g => g.OrderBy(x => x.TempoParcial).First())
            .OrderBy(x => x.TempoParcial).Take(LimiteEntradasTroca).ToList();
        entradasB = entradasB
            .GroupBy(x => (x.Perna.ParadaEmbarque.ParadaId,
                x.Perna.Embarque.LinhaId, x.Perna.Embarque.SentidoId))
            .Select(g => g.OrderBy(x => x.TempoParcial).First())
            .OrderBy(x => x.TempoParcial).Take(LimiteEntradasTroca).ToList();

        // Pareia paradas, nao entradas: grade de celulas do tamanho
        // do raio de troca, olhando a celula e as vizinhas. So
        // paradas iguais ou a ate RaioTrocaMetros viram combinacao
        // de entradas, entao o custo nao explode no Centro denso.
        var paradasB = entradasB
            .GroupBy(x => x.Perna.ParadaEmbarque.ParadaId)
            .Select(g => (Parada: g.First().Perna.ParadaEmbarque, Entradas: g.ToArray()))
            .ToArray();
        // Celula maior que o raio de troca (0,005 grau ~ 512 m de
        // longitude no Rio), senao a vizinhanca 3x3 perde troca
        // valida a 500 m.
        const double celula = 0.005;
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
                        var candidata = new CandidataBaldeacao(
                            primeira, segunda, distanciaTroca, tempo);
                        if (melhores.TryGetValue(chave, out var atual)
                            && CriterioBaldeacao(atual, ordenacao)
                                <= CriterioBaldeacao(candidata, ordenacao)) continue;
                        melhores[chave] = candidata;
                    }
                }
            }
        }
        return melhores.Values
            .OrderBy(x => CriterioBaldeacao(x, ordenacao))
            .ThenBy(x => x.TempoTotalMinutos)
            .ThenBy(x => x.Primeira.Embarque.LinhaCodigo, StringComparer.Ordinal)
            .ThenBy(x => x.Segunda.Embarque.LinhaCodigo, StringComparer.Ordinal)
            .Take(PoolBaldeacoes).ToArray();
    }

    internal static double CriterioBaldeacao(
        CandidataBaldeacao x, string ordenacao) => ordenacao == "caminhada"
        ? x.Primeira.ParadaEmbarque.DistanciaMetros + x.DistanciaTrocaMetros
            + x.Segunda.ParadaDesembarque.DistanciaMetros
        : x.TempoTotalMinutos;

    internal static OpcaoRota OpcaoDe(Candidata direta, decimal? tarifa) => new(
        direta, null, ModalChave(direta.Embarque.ModalNome),
        direta.TempoTotalMinutos,
        (direta.ParadaEmbarque.DistanciaMetros
            + direta.ParadaDesembarque.DistanciaMetros) * FatorCaminhadaLinhaReta,
        0, tarifa, direta.Embarque.LinhaCodigo);

    internal static OpcaoRota OpcaoDe(
        CandidataBaldeacao baldeacao, decimal? tarifaPrimeira,
        decimal? tarifaSegunda) => new(
        null, baldeacao,
        ModalChave(baldeacao.Primeira.Embarque.ModalNome) + "+"
            + ModalChave(baldeacao.Segunda.Embarque.ModalNome),
        baldeacao.TempoTotalMinutos,
        (baldeacao.Primeira.ParadaEmbarque.DistanciaMetros
            + baldeacao.DistanciaTrocaMetros
            + baldeacao.Segunda.ParadaDesembarque.DistanciaMetros)
            * FatorCaminhadaLinhaReta,
        1,
        tarifaPrimeira is not null && tarifaSegunda is not null
            ? tarifaPrimeira + tarifaSegunda : null,
        baldeacao.Primeira.Embarque.LinhaCodigo + " + "
            + baldeacao.Segunda.Embarque.LinhaCodigo);

    // Comparador da ordenacao escolhida; tempo desempata sempre e
    // tarifa desconhecida vai por ultimo no valor, nunca como zero.
    internal static int CompararOpcoes(
        OpcaoRota a, OpcaoRota b, string ordenacao)
    {
        var primario = ordenacao switch
        {
            "caminhada" => a.CaminhadaMetros.CompareTo(b.CaminhadaMetros),
            "valor" => (a.Tarifa is null, a.Tarifa ?? 0m)
                .CompareTo((b.Tarifa is null, b.Tarifa ?? 0m)),
            "trocas" => a.Trocas.CompareTo(b.Trocas),
            _ => a.TempoTotalMinutos.CompareTo(b.TempoTotalMinutos)
        };
        if (primario != 0) return primario;
        var tempo = a.TempoTotalMinutos.CompareTo(b.TempoTotalMinutos);
        if (tempo != 0) return tempo;
        var assinatura = string.CompareOrdinal(a.Assinatura, b.Assinatura);
        return assinatura != 0 ? assinatura
            : string.CompareOrdinal(a.LinhaCodigo, b.LinhaCodigo);
    }

    // Selecao diversa: rodizio entre assinaturas modais (grupos
    // ordenados pela melhor opcao de cada um, criterio escolhido
    // dentro do grupo) ate o limite; a lista final sai ordenada
    // pelo criterio, com a diversidade ja garantida no conjunto.
    internal static IReadOnlyList<OpcaoRota> SelecionarDiversas(
        IReadOnlyList<OpcaoRota> pool, string ordenacao, int limite)
    {
        var grupos = pool
            .GroupBy(x => x.Assinatura)
            .Select(g => g.OrderBy(x => x,
                Comparer<OpcaoRota>.Create((a, b) =>
                    CompararOpcoes(a, b, ordenacao))).ToArray())
            .OrderBy(g => g[0], Comparer<OpcaoRota>.Create((a, b) =>
                CompararOpcoes(a, b, ordenacao)))
            .ToArray();
        var escolhidas = new List<OpcaoRota>();
        for (var rodada = 0; escolhidas.Count < limite; rodada++)
        {
            var entrou = false;
            foreach (var grupo in grupos)
            {
                if (rodada >= grupo.Length) continue;
                escolhidas.Add(grupo[rodada]);
                entrou = true;
                if (escolhidas.Count >= limite) break;
            }
            if (!entrou) break;
        }
        escolhidas.Sort((a, b) => CompararOpcoes(a, b, ordenacao));
        return escolhidas;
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
            perna.Embarque.SentidoNome, ModalChave(perna.Embarque.ModalNome),
            RespostaParada(embarque, perna.Embarque),
            RespostaParada(desembarque, perna.Desembarque),
            Arredondar(perna.DistanciaViagemMetros / VelocidadeModal(ModalChave(perna.Embarque.ModalNome))),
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

    private static EtapaRotaResposta EtapaEspera(ParadaProxima parada, string modalChave = "onibus") => new(
        "espera",
        $"Espera assumida de {EsperaModal(modalChave):0.#} min em {parada.Nome} (estimativa por modal, sem tempo real nesta medição).",
        Arredondar(EsperaModal(modalChave)), 0,
        [[parada.Latitude, parada.Longitude]]);

    private static EtapaRotaResposta EtapaViagem(PernaRotaResposta perna) => new(
        "viagem",
        $"{ModalRotulo(perna.Modal)} {perna.LinhaCodigo} sentido {perna.SentidoNome}, de {perna.Embarque.Nome} até {perna.Desembarque.Nome}. Tempo estimado pela velocidade típica do modal.",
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
            EtapaEspera(candidata.ParadaEmbarque, perna.Modal),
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
            candidata.Embarque.SentidoNome, perna.Modal,
            Arredondar(candidata.TempoTotalMinutos),
            Arredondar(TempoCaminhada(candidata.ParadaEmbarque.DistanciaMetros)
                + TempoCaminhada(candidata.ParadaDesembarque.DistanciaMetros)),
            Arredondar(EsperaModal(perna.Modal)), perna.TempoViagemMinutos,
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
            Arredondar(EsperaModal(segunda.Modal)), Arredondar(PenalidadeTrocaMinutos));
        var etapaTroca = new EtapaRotaResposta("baldeacao",
            mesmaParada
                ? $"Baldeação em {paradaTrocaA.Nome}: desça de {ModalRotulo(primeira.Modal)} {primeira.LinhaCodigo} e embarque em {ModalRotulo(segunda.Modal)} {segunda.LinhaCodigo} na mesma parada. Penalidade de troca de {PenalidadeTrocaMinutos:0.#} min, além da espera assumida."
                : $"Baldeação com caminhada estimada de {caminhadaTrocaMetros:0} m (linha reta, sem caminho real) de {paradaTrocaA.Nome} até {paradaTrocaB.Nome}: desça de {ModalRotulo(primeira.Modal)} {primeira.LinhaCodigo} e embarque em {ModalRotulo(segunda.Modal)} {segunda.LinhaCodigo}. Penalidade de troca de {PenalidadeTrocaMinutos:0.#} min, além da espera assumida.",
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
            EtapaEspera(candidata.Primeira.ParadaEmbarque, primeira.Modal),
            EtapaViagem(primeira),
            etapaTroca,
            EtapaEspera(paradaTrocaB, segunda.Modal),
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
            $"{primeira.SentidoNome} + {segunda.SentidoNome}", primeira.Modal,
            Arredondar(candidata.TempoTotalMinutos),
            Arredondar(TempoCaminhada(candidata.Primeira.ParadaEmbarque.DistanciaMetros)
                + tempoCaminhadaTroca
                + TempoCaminhada(candidata.Segunda.ParadaDesembarque.DistanciaMetros)),
            Arredondar(EsperaModal(primeira.Modal) + EsperaModal(segunda.Modal)),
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
        if (pontos.Count < 2) return null;
        // Douglas-Peucker 12 m: corta o payload sem mudar o desenho
        // visivel no mapa (a rota vinha com 200+ KB de geometria).
        var manter = new bool[pontos.Count];
        manter[0] = manter[^1] = true;
        void Simplificar(int ini, int fim)
        {
            var maior = 0.0; var indice = -1;
            for (var i = ini + 1; i < fim; i++)
            {
                var d = DistanciaPontoSegmento(pontos[i], pontos[ini], pontos[fim]);
                if (d > maior) { maior = d; indice = i; }
            }
            if (indice < 0 || maior <= 12) return;
            manter[indice] = true;
            Simplificar(ini, indice); Simplificar(indice, fim);
        }
        Simplificar(0, pontos.Count - 1);
        return pontos.Where((_, i) => manter[i]).ToArray();
    }

    private static double DistanciaPontoSegmento(
        double[] ponto, double[] a, double[] b)
    {
        const double metrosPorGrau = 111_320;
        var px = ponto[1] * metrosPorGrau; var py = ponto[0] * metrosPorGrau;
        var ax = a[1] * metrosPorGrau; var ay = a[0] * metrosPorGrau;
        var bx = b[1] * metrosPorGrau; var by = b[0] * metrosPorGrau;
        var dx = bx - ax; var dy = by - ay;
        var t = dx * dx + dy * dy <= 0 ? 0
            : Math.Clamp(((px - ax) * dx + (py - ay) * dy) / (dx * dx + dy * dy), 0, 1);
        var ex = px - (ax + t * dx); var ey = py - (ay + t * dy);
        return Math.Sqrt(ex * ex + ey * ey);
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
        // restrito a paradas com ocorrencia ativa (qualquer modal)
        // para o limite nao ser gasto com parada sem linha.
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
      WHERE o.""ParadaId"" = p.""Id"")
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
        var faltantes = ids.Where(id => !CacheGeometrias.TryGetValue(id, out var c)
            || c.Expira <= DateTimeOffset.UtcNow).ToArray();
        if (faltantes.Length > 0)
        {
            var versoes = await db.PadroesVersoes.AsNoTracking()
                .Where(x => faltantes.Contains(x.Id))
                .Select(x => new { x.Id, x.Geometria }).ToListAsync(ct);
            if (CacheGeometrias.Count > 256) CacheGeometrias.Clear();
            foreach (var versao in versoes)
                CacheGeometrias[versao.Id] = (DateTimeOffset.UtcNow.AddMinutes(30),
                    versao.Geometria.Coordinates
                        .Select(c => (Latitude: c.Y, Longitude: c.X)).ToArray());
        }
        var coordenadas = ids.Where(CacheGeometrias.ContainsKey)
            .ToDictionary(id => id, id => CacheGeometrias[id].Pontos);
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
        (double Latitude, double Longitude, string Nome) Destino, double Raio,
        OpcoesRotas Opcoes)
        Validar(RotaDiretaRequest? pedido)
    {
        if (pedido?.Origem is null || pedido.Destino is null)
            throw new ArgumentException("Informe origem e destino com latitude e longitude.");
        var raio = pedido.RaioCaminhadaMetros ?? RaioPadraoMetros;
        if (!double.IsFinite(raio) || raio <= 0 || raio > RaioMaximoMetros)
            throw new ArgumentException(
                $"raioCaminhadaMetros deve ser maior que 0 e no máximo {RaioMaximoMetros:0}.");
        return (ValidarLugar(pedido.Origem, "origem"),
            ValidarLugar(pedido.Destino, "destino"), raio,
            ValidarOpcoes(pedido));
    }

    private static OpcoesRotas ValidarOpcoes(RotaDiretaRequest pedido)
    {
        IReadOnlySet<string>? modais = null;
        if (pedido.ModaisPermitidos is not null)
        {
            var normalizados = pedido.ModaisPermitidos
                .Select(x => (x ?? "").Trim().ToLowerInvariant())
                .Where(x => x.Length > 0).Distinct().ToArray();
            if (normalizados.Length == 0)
                throw new ArgumentException(
                    "modaisPermitidos precisa de ao menos um modal: "
                    + string.Join(", ", ModaisConhecidos) + ".");
            var invalidos = normalizados
                .Where(x => !ModaisConhecidos.Contains(x)).ToArray();
            if (invalidos.Length > 0)
                throw new ArgumentException(
                    $"modaisPermitidos inválido: {string.Join(", ", invalidos)}. "
                    + "Use apenas: " + string.Join(", ", ModaisConhecidos) + ".");
            modais = normalizados.ToHashSet();
        }
        var ordenacao = string.IsNullOrWhiteSpace(pedido.Ordenacao)
            ? "tempo" : pedido.Ordenacao.Trim().ToLowerInvariant();
        if (!OrdenacoesConhecidas.Contains(ordenacao))
            throw new ArgumentException(
                $"ordenacao inválida: {pedido.Ordenacao}. Use apenas: "
                + string.Join(", ", OrdenacoesConhecidas) + ".");
        var limite = pedido.Limite ?? LimiteRotasPadrao;
        if (limite < 1 || limite > LimiteRotasMaximo)
            throw new ArgumentException(
                $"limite deve ser de 1 a {LimiteRotasMaximo}.");
        return new(modais, ordenacao, limite);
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
