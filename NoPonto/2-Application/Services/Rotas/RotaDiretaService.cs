using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.Rotas;

namespace NoPonto.Application.Rotas;

// Rotas multimodais em sombra para o adm: direta, com uma ou com
// duas baldeacoes na busca comum e cadeia dirigida de ate seis
// pernas quando as linhas forcadas cobrem todas elas, com filtro
// de modais, linhas preferidas ou
// forcadas pela pessoa, ordenacao escolhida (tempo, caminhada,
// valor ou trocas) e selecao diversa por assinatura modal para
// combo brt+brt+metro nao sumir atras de onibus+onibus. Usa so a versao
// atual de cada padrao (mesma regra da leitura V2), paradas proximas
// via PostGIS com limite duro e tempos estimados rotulados: caminhada
// em linha reta com fator de correcao, espera assumida por embarque,
// penalidade fixa de troca e viagem pela distancia acumulada do
// padrao dividida pela velocidade tipica. Sem tempo real, sem
// frequencia e sem grafo em memoria. Opcoes equivalentes (mesma estrutura/paradas/tarifa por perna,
// mudando so a linha) ocupam uma vaga so: a representante carrega
// as outras linhas em pernas[].alternativas, e os pools tem teto
// por estrutura para equivalentes nao expulsarem estruturas
// diferentes antes da selecao. linhaNomeExibicao traz o nome para
// a tela ("Trem Santa Cruz", "Metrô Linha 1") sem mudar o
// linhaCodigo guardado. A baldeacao parte dos padroes
// que servem origem e destino (com teto), le as ocorrencias desses
// padroes uma vez de cada lado e pareia paradas de troca iguais ou
// proximas por grade geografica, sem combinatoria aberta. A perna
// do meio das duas baldeacoes e descoberta pelas paradas vizinhas
// (ate o raio de troca) dos pontos de troca dos dois lados: padrao
// que serve vizinha dos dois lados, na ordem, vira candidato com
// teto e cota por modal. Geometria,
// Estacao de BRT e uma so mesmo com plataformas em paradas
// distintas (ex.: Terminal Alvorada :: Plataforma A16 e A18,
// possivelmente alem dos 500 m de troca): mesma estacao por
// ParadaPaiId ou pelo nome sem a plataforma pareia BRT com BRT
// sem caminhada, sem penalidade de troca e sem tarifa na
// segunda perna de BRT, e o OSRM nao refina essa troca.
// Geometria,
// paradas e tarifa so sao lidas para as rotas devolvidas e suas
// alternativas, dentro dos tetos de payload. Cada perna e
// alternativa leva tambem o trecho do padrao antes do embarque
// (geometriaAntesEmbarque e paradasAntesEmbarque, teto de
// 12 km), para a tela mostrar o veiculo chegando; ele nao entra
// em tempo, tarifa nem paradas da viagem.
public sealed partial class RotaDiretaService(
    TransporteDbContext db, CaminhadaRealService? caminhadaReal = null)
{
    // Raio padrao de caminhada ate a parada/estacao: 1000 m.
    // Estacao de metro/trem/BRT tem espacamento grande e a mais
    // proxima do destino pode ficar logo alem de 800 m (ex.:
    // Afonso Pena a 804 m da UVA Tijuca, fora do raio antigo, o
    // que escondia qualquer rota terminando na linha 1). O custo
    // fica contido pelos tetos de paradas candidatas e de
    // padroes por lado, que nao mudam.
    internal const double RaioPadraoMetros = 1000;
    internal const double RaioMaximoMetros = 2000;
    internal const int LimiteParadasCandidatas = 100;
    internal const int LimiteRotasPadrao = 10;
    internal const int LimiteRotasMaximo = 12;
    // Pool antes da selecao diversa: maior que a resposta para a
    // assinatura modal rara (onibus+trem, brt+metro) ter chance de
    // entrar mesmo perdendo no tempo para varias onibus+onibus.
    internal const int PoolDiretas = 30;
    internal const int PoolBaldeacoes = 100;
    internal const int PoolDuasBaldeacoes = 100;
    // Equivalentes (mesma estrutura e paradas, mudando so a linha
    // de uma perna) nao podem encher o pool nem as vagas da
    // resposta: no pool entram no maximo 12 por estrutura e na
    // resposta uma representante carrega as outras linhas em
    // pernas[].alternativas (no maximo 6 por perna e 24 no total
    // da resposta, para geometria/paradas nao explodirem o
    // payload no servidor fraco).
    internal const int LimiteEquivalentesPorEstruturaPool = 12;
    internal const int LimiteAlternativasPorPerna = 6;
    internal const int LimiteAlternativasResposta = 24;
    internal const int MaximoBaldeacoesTeto = 2;
    // Cadeia de linhas forcadas completa: ate 6 linhas cobrindo
    // todas as pernas (maximoBaldeacoes de 3 a 5). A busca dela e
    // dirigida (so padroes das linhas pedidas, posicao a
    // posicao), entao o teto maior nao abre combinatoria.
    internal const int MaximoLinhasForcadas = 6;
    internal const int MaximoBaldeacoesCadeiaForcada = 5;
    internal const int PoolCadeiaForcada = 30;
    // Tetos da cadeia forcada: padroes por posicao (variantes da
    // linha pedida), parciais guardadas entre posicoes e pernas
    // geradas por posicao antes da dominancia.
    internal const int LimitePadroesPorPosicaoForcada = 6;
    internal const int LimiteParciaisCadeiaForcada = 4000;
    internal const int LimitePernasGeradasCadeiaForcada = 60000;
    // Bonus de ordenacao/selecao por perna em linha preferida ou
    // forcada: empurra a rota pedida para a lista sem mudar o
    // tempo exibido, que continua sendo a estimativa honesta.
    internal const double BonusLinhaPreferidaMinutos = 8;
    // Tetos da baldeacao para o servidor fraco: padroes por lado
    // (com cota por modal, para trem/metro/brt/vlt/barca nao serem
    // expulsos por onibus), ocorrencias lidas por lado e entradas
    // de troca avaliadas.
    internal const int LimitePadroesBaldeacao = 70;
    internal const int CotaModalPadroes = 12;
    internal const int LimiteOcorrenciasTroca = 30000;
    internal const int LimiteEntradasTroca = 8000;
    // Tetos da perna do meio: pontos de troca de referencia por
    // lado, paradas vizinhas lidas, padroes do meio e parciais de
    // duas pernas antes de fechar com a ultima.
    internal const int LimiteReferenciasTroca = 2000;
    internal const int LimiteReferenciasPorLinha = 30;
    internal const int LimiteParadasVizinhas = 6000;
    internal const int LimitePadroesMeio = 80;
    internal const int LimiteParciaisDuasBaldeacoes = 8000;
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
    // Trecho antes do embarque devolvido em cada perna e
    // alternativa para ver o veiculo chegando: 12 km cobre a
    // espera tipica mesmo em modal rapido, sem mandar a linha
    // inteira em cada uma das rotas e alternativas da resposta.
    // A simplificacao dele e mais forte que a da viagem (25 m
    // contra 12 m) porque ele e so referencia no mapa.
    internal const double TrechoAntesEmbarqueMetros = 12000;
    internal const double ToleranciaAntesEmbarqueMetros = 25;
    // Sem geometria do padrao, o antes sai das paradas anteriores
    // ao embarque: no maximo estas, terminando na do embarque.
    internal const int LimiteParadasAntesEmbarque = 40;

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
    // Nome da linha para mostrar na tela. O codigo guardado de
    // trem/metro e interno (TREM-SANTA-CRUZ, METRO-1) e continua
    // indo em linhaCodigo para quem casa linha por codigo; o nome
    // de exibicao junta o modal ao nome da linha ("Trem Santa
    // Cruz", "Metrô Linha 1"). Sem nome guardado, deriva do
    // codigo. Nos outros modais e modal + codigo ("Ônibus 884",
    // "BRT 10"), salvo VLT/barca com nome proprio guardado.
    internal static string NomeExibicaoLinha(
        string modalChave, string? codigo, string? nome)
    {
        var cod = (codigo ?? "").Trim();
        var nom = (nome ?? "").Trim();
        var rotulo = ModalRotulo(modalChave);
        if (nom.StartsWith(rotulo, StringComparison.OrdinalIgnoreCase)
            && nom.Length > rotulo.Length)
            return rotulo + nom[rotulo.Length..];
        switch (modalChave)
        {
            case "trem":
                return "Trem " + (nom.Length > 0 ? nom
                    : TituloDoCodigo(cod, "TREM"));
            case "metro":
                if (nom.Length > 0)
                    return "Metrô " + (nom.Length > 0 && nom.All(char.IsDigit)
                        ? "Linha " + nom : nom);
                var resto = TituloDoCodigo(cod, "METRO");
                return "Metrô " + (resto.Length > 0 && resto.All(char.IsDigit)
                    ? "Linha " + resto : resto);
            case "vlt":
            case "barca":
                return rotulo + " " + (nom.Length > 0 ? nom : cod);
            default:
                return rotulo + " " + cod;
        }
    }

    // "TREM-SANTA-CRUZ" sem o prefixo vira "Santa Cruz";
    // "METRO-LINHA-1" vira "Linha 1"; "METRO-1" vira "1".
    private static string TituloDoCodigo(string codigo, string prefixo)
    {
        var partes = codigo.Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Where(x => !x.Equals(prefixo, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.All(char.IsDigit) ? x
                : char.ToUpperInvariant(x[0])
                    + x[1..].ToLowerInvariant());
        var titulo = string.Join(" ", partes);
        return titulo.Length > 0 ? titulo : codigo;
    }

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
        // Estacao mae quando a parada e plataforma dela; junto
        // com o nome sem plataforma, diz se duas paradas de BRT
        // sao a mesma estacao.
        public Guid? ParadaPaiId { get; set; }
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
        double Latitude, double Longitude, Guid? ParadaPaiId = null);

    internal sealed record PernaCandidata(
        OcorrenciaCandidata Embarque, OcorrenciaCandidata Desembarque,
        ParadaProxima ParadaEmbarque, ParadaProxima ParadaDesembarque,
        double DistanciaViagemMetros);

    internal sealed record CandidataBaldeacao(
        PernaCandidata Primeira, PernaCandidata Segunda,
        double DistanciaTrocaMetros, double TempoTotalMinutos);

    internal sealed record CandidataDuasBaldeacoes(
        PernaCandidata Primeira, PernaCandidata Segunda,
        PernaCandidata Terceira, double DistanciaTroca1Metros,
        double DistanciaTroca2Metros, double TempoTotalMinutos);

    // Cadeia de linhas forcadas completa (4 a 6 pernas): as
    // pernas na ordem pedida, a caminhada de cada troca entre
    // vizinhas e o tempo total estimado, no mesmo desenho das
    // outras candidatas.
    internal sealed record CandidataCadeiaForcada(
        IReadOnlyList<PernaCandidata> Pernas,
        IReadOnlyList<double> DistanciasTrocaMetros,
        double TempoTotalMinutos);

    // Linha pedida pela pessoa: codigo normalizado e modal
    // opcional ("brt:10", "metro:1", "884"). Original e o texto
    // como veio, para devolver em linhasPreferidasAtendidas.
    internal sealed record LinhaEspecificada(
        string? Modal, string Codigo, string Original);

    // Opcoes validadas do pedido: modais permitidos (null = todos),
    // ordenacao, limite da resposta, teto de baldeacoes e linhas
    // preferidas/forcadas ja normalizadas.
    internal sealed record OpcoesRotas(
        IReadOnlySet<string>? ModaisPermitidos, string Ordenacao, int Limite,
        int MaximoBaldeacoes = MaximoBaldeacoesTeto,
        IReadOnlyList<LinhaEspecificada>? LinhasPreferidas = null,
        IReadOnlyList<LinhaEspecificada>? LinhasForcadas = null)
    {
        public IReadOnlyList<LinhaEspecificada> Preferidas =>
            LinhasPreferidas ?? [];
        public IReadOnlyList<LinhaEspecificada> Forcadas =>
            LinhasForcadas ?? [];
        // Para poda e prioridade na busca, forcada vale como
        // preferida: quem forcou a linha quer ela no pool.
        public IReadOnlyList<LinhaEspecificada> Prioritarias =>
            [.. Preferidas, .. Forcadas];
        // Cadeia forcada completa: as forcadas cobrem todas as
        // pernas e sao mais do que a busca comum alcanca. So ela
        // libera maximoBaldeacoes acima do teto comum.
        public bool CadeiaForcadaCompleta =>
            Forcadas.Count >= MaximoBaldeacoesTeto + 2
            && Forcadas.Count == MaximoBaldeacoes + 1;
    }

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
        decimal? Tarifa, string LinhaCodigo)
    {
        public CandidataDuasBaldeacoes? DuasBaldeacoes { get; init; }
        public CandidataCadeiaForcada? CadeiaForcada { get; init; }
        // Pernas em linha preferida e quais preferencias a rota
        // atende: entram no criterio, nao no tempo exibido.
        public int PernasPreferidas { get; init; }
        public IReadOnlyList<string> LinhasPreferidasAtendidas { get; init; } = [];
        // Tarifa de cada perna, na ordem: entra na chave de
        // equivalencia (mesma estrutura com tarifa diferente nao
        // e a mesma opcao para a tela agrupar).
        public IReadOnlyList<decimal?> TarifasPernas { get; init; } = [];
        // Opcoes equivalentes a esta (mesma estrutura, paradas,
        // modal e tarifa por perna, mudando so a linha de alguma
        // perna), ordenadas pelo criterio: a representante ocupa
        // uma vaga na resposta e as outras viram alternativas por
        // perna. Preenchido na selecao diversa.
        public IReadOnlyList<OpcaoRota> Equivalentes { get; init; } = [];
        // Trechos a pe refinados pelo OSRM foot; null quando a
        // caminhada inteira ficou na reta estimada.
        public CaminhadaOpcao? Caminhada { get; init; }
        // Caminhada pesa mais que o relogio no criterio (tempo
        // exibido nao muda): sem isso, andar ate uma parada mais
        // adiante na linha vence a parada perto por economizar
        // poucos minutos de viagem, trocando onibus por rua.
        public double TempoCriterio => TempoTotalMinutos
            + CaminhadaMetros / RotaDiretaService.CaminhadaMetrosPorMinuto * 0.75
            - RotaDiretaService.BonusLinhaPreferidaMinutos * PernasPreferidas;
    }

    // Parada vizinha de um ponto de troca, lida do PostGIS para
    // descobrir a perna do meio.
    internal sealed class ParadaVizinha
    {
        public Guid ReferenciaId { get; set; }
        public Guid ParadaId { get; set; }
        public Guid? ParadaPaiId { get; set; }
        public string Nome { get; set; } = "";
        public double Latitude { get; set; }
        public double Longitude { get; set; }
    }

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
        var linhasCache = string.Join(",", opcoes.Preferidas.Select(x => x.Original))
            + "!" + string.Join(",", opcoes.Forcadas.Select(x => x.Original));
        var chaveCache = $"{origem.Latitude:F4},{origem.Longitude:F4}>{destino.Latitude:F4},{destino.Longitude:F4}@{raio:0}|{modaisCache}|{opcoes.Ordenacao}|{opcoes.Limite}|{opcoes.MaximoBaldeacoes}|{linhasCache}";
        if (CacheRotas.TryGetValue(chaveCache, out var emCache)
            && emCache.Expira > DateTimeOffset.UtcNow)
            return emCache.Resposta;
        var resposta = await CalcularSemCacheAsync(origem, destino, raio, opcoes, ct);
        if (CacheRotas.Count > 256) CacheRotas.Clear();
        CacheRotas[chaveCache] = (DateTimeOffset.UtcNow.AddMinutes(5), resposta);
        return resposta;
    }

    // Progressivo: com teto de duas baldeacoes, emite primeiro o
    // resultado parcial (direta e uma baldeacao, completa=false)
    // e depois o final, que pode trocar a lista. Com teto menor,
    // emite so o final. Cada evento tem o mesmo formato de rotas
    // da resposta comum, entao a tela reaproveita o adaptador.
    public async Task CalcularProgressivoAsync(
        RotaDiretaRequest? pedido,
        Func<RotasProgressoResposta, Task> emitir, CancellationToken ct)
    {
        var (_, _, _, opcoes) = Validar(pedido);
        if (opcoes.MaximoBaldeacoes == MaximoBaldeacoesTeto)
        {
            // Com tres linhas forcadas o parcial de uma baldeacao
            // nao tem como cumprir o pedido: emite vazio avisando,
            // sem mostrar rota que a pessoa nao pediu.
            var parcial = opcoes.Forcadas.Count > 2
                ? new RotasDiretaResposta([], null)
                : await CalcularAsync(ClonarPedido(pedido!, 1), ct);
            await emitir(new RotasProgressoResposta(
                "parcial", "direta_e_uma_baldeacao", false, 1,
                parcial.Rotas,
                parcial.Rotas.Count == 0
                    ? "Ainda sem rota direta ou com uma baldeação; calculando com duas baldeações."
                    : null));
        }
        var final = await CalcularAsync(pedido, ct);
        await emitir(new RotasProgressoResposta(
            "final", "final", true, opcoes.MaximoBaldeacoes,
            final.Rotas, final.MotivoSemRota));
    }

    private static RotaDiretaRequest ClonarPedido(
        RotaDiretaRequest pedido, int maximoBaldeacoes) => new()
    {
        Origem = pedido.Origem, Destino = pedido.Destino,
        RaioCaminhadaMetros = pedido.RaioCaminhadaMetros,
        ModaisPermitidos = pedido.ModaisPermitidos,
        Ordenacao = pedido.Ordenacao, Limite = pedido.Limite,
        MaximoBaldeacoes = maximoBaldeacoes,
        LinhasPreferidas = pedido.LinhasPreferidas,
        LinhasForcadas = pedido.LinhasForcadas
    };

    private static RotasDiretaResposta Resposta(
        IReadOnlyList<RotaDiretaResposta> rotas, string? motivo,
        OpcoesRotas opcoes) => new(rotas, motivo)
    {
        Completa = true, EtapaCalculo = "final",
        MaximoBaldeacoesConsiderado = opcoes.MaximoBaldeacoes
    };

    private async Task<RotasDiretaResposta> CalcularSemCacheAsync(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        double raio, OpcoesRotas opcoes, CancellationToken ct)
    {
        var paradasOrigem = await ParadasProximasAsync(origem, raio, ct);
        if (paradasOrigem.Count == 0)
            return Resposta([], "Nenhuma parada perto da origem dentro do raio de caminhada.", opcoes);
        var paradasDestino = await ParadasProximasAsync(destino, raio, ct);
        if (paradasDestino.Count == 0)
            return Resposta([], "Nenhuma parada perto do destino dentro do raio de caminhada.", opcoes);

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

        // Cadeia forcada completa nao passa pela busca comum:
        // as pernas ja estao decididas pela pessoa e a busca e
        // dirigida posicao a posicao, sem pool de outras linhas.
        var cadeias = opcoes.CadeiaForcadaCompleta
            ? await CadeiaForcadaAsync(origem, destino,
                paradasOrigem, paradasDestino, opcoes, ct)
            : (IReadOnlyList<CandidataCadeiaForcada>)[];
        var diretas = opcoes.CadeiaForcadaCompleta
            ? (IReadOnlyList<Candidata>)[]
            : Combinar(paradasOrigem, paradasDestino, ocorrencias,
                opcoes.ModaisPermitidos, opcoes.Ordenacao,
                opcoes.Prioritarias);
        // Sem poda por tempo: mesmo com direta rapida, a baldeacao
        // de outro modal pode ser a opcao que a pessoa quer ver.
        var contexto = !opcoes.CadeiaForcadaCompleta
                && opcoes.MaximoBaldeacoes >= 1
            ? await PrepararContextoBaldeacaoAsync(
                paradasOrigem, paradasDestino, ocorrencias, opcoes, ct)
            : null;
        var baldeacoes = contexto is null
            ? (IReadOnlyList<CandidataBaldeacao>)[]
            : CombinarBaldeacao(origem, destino, contexto.Embarques,
                contexto.Desembarques, contexto.OcorrenciasA,
                contexto.OcorrenciasB, opcoes.ModaisPermitidos,
                opcoes.Ordenacao, opcoes.Prioritarias);
        var duasBaldeacoes = contexto is not null
                && opcoes.MaximoBaldeacoes >= MaximoBaldeacoesTeto
            ? await DuasBaldeacoesAsync(origem, destino, contexto, opcoes, ct)
            : (IReadOnlyList<CandidataDuasBaldeacoes>)[];
        if (diretas.Count == 0 && baldeacoes.Count == 0
            && duasBaldeacoes.Count == 0 && cadeias.Count == 0)
            return Resposta([], MotivoSemRota(opcoes), opcoes);

        // Tarifa do pool inteiro antes de selecionar: ordenacao por
        // valor precisa dela, e a selecao diversa nao pode depender
        // so das rotas que ja teriam vencido no tempo.
        var tarifas = await TarifasAsync(
            diretas.Select(x => x.Embarque)
                .Concat(baldeacoes.SelectMany(x =>
                    new[] { x.Primeira.Embarque, x.Segunda.Embarque }))
                .Concat(duasBaldeacoes.SelectMany(x => new[]
                {
                    x.Primeira.Embarque, x.Segunda.Embarque,
                    x.Terceira.Embarque
                }))
                .Concat(cadeias.SelectMany(x =>
                    x.Pernas.Select(perna => perna.Embarque))), ct);
        decimal? TarifaDe(PernaCandidata perna) =>
            tarifas.GetValueOrDefault(perna.Embarque.LinhaId);
        var pool = diretas
            .Select(x => OpcaoDe(x,
                tarifas.GetValueOrDefault(x.Embarque.LinhaId), opcoes))
            .Concat(baldeacoes.Select(x => OpcaoDe(x,
                TarifaDe(x.Primeira), TarifaDe(x.Segunda), opcoes)))
            .Concat(duasBaldeacoes.Select(x => OpcaoDe(x,
                TarifaDe(x.Primeira), TarifaDe(x.Segunda),
                TarifaDe(x.Terceira), opcoes)))
            .Concat(cadeias.Select(x => OpcaoDe(x,
                x.Pernas.Select(TarifaDe).ToArray(), opcoes)))
            .ToArray();
        // Linha forcada e filtro, nao bonus: rota que nao usa as
        // forcadas na ordem nao entra, e se nenhuma cumpre o
        // motivo diz isso em vez de devolver outra coisa.
        if (opcoes.Forcadas.Count > 0)
        {
            pool = pool.Where(x => CumpreForcadas(
                PernasDaOpcao(x), opcoes.Forcadas)).ToArray();
            if (pool.Length == 0)
                return Resposta([], MotivoSemRota(opcoes), opcoes);
        }
        pool = await RefinarCaminhadaAsync(origem, destino, pool, ct);
        var escolhidas = await AnexarGeometriasCaminhadaAsync(
            origem, destino,
            SelecionarDiversas(pool, opcoes.Ordenacao, opcoes.Limite), ct);

        // Alternativas por perna de cada representante, com teto
        // total na resposta: geometria e paradas so sao lidas
        // para representante + alternativas que vao sair.
        var orcamentoAlternativas = LimiteAlternativasResposta;
        var alternativasPorRota = escolhidas.Select(escolhida =>
        {
            var alternativas = AlternativasPorPerna(escolhida,
                orcamentoAlternativas);
            orcamentoAlternativas -= alternativas.Sum(x => x.Count);
            return alternativas;
        }).ToArray();
        var trechos = escolhidas
            .SelectMany((escolhida, i) => PernasDaOpcao(escolhida)
                .Concat(alternativasPorRota[i].SelectMany(x => x)))
            .Select(perna => TrechoDe(perna.Embarque, perna.Desembarque))
            .Distinct().ToArray();
        var geometrias = await GeometriasAsync(trechos, ct);
        var paradasPorTrecho = await ParadasDosTrechosAsync(trechos, ct);
        IReadOnlyList<ParadaRotaResposta> ParadasDe(PernaCandidata perna) =>
            paradasPorTrecho.TryGetValue(
                TrechoDe(perna.Embarque, perna.Desembarque), out var trecho)
                ? trecho.Paradas : [];
        IReadOnlyList<ParadaRotaResposta> ParadasAntesDe(
            PernaCandidata perna) =>
            paradasPorTrecho.TryGetValue(
                TrechoDe(perna.Embarque, perna.Desembarque), out var trecho)
                ? trecho.ParadasAntes : [];
        double[][]? GeometriaDe(PernaCandidata perna) =>
            geometrias.TryGetValue(
                TrechoDe(perna.Embarque, perna.Desembarque), out var g)
                ? g.Geometria : null;
        double[][] AntesDe(PernaCandidata perna) =>
            geometrias.TryGetValue(
                TrechoDe(perna.Embarque, perna.Desembarque), out var g)
                ? g.AntesEmbarque : [];

        var rotas = new List<RotaDiretaResposta>();
        for (var i = 0; i < escolhidas.Count; i++)
        {
            var escolhida = escolhidas[i];
            var pernas = PernasDaOpcao(escolhida);
            var alternativas = alternativasPorRota[i]
                .Select((daPerna, indicePerna) =>
                    (IReadOnlyList<AlternativaPernaRotaResposta>)
                    daPerna.Select(perna => MontarAlternativa(perna,
                        GeometriaDe(perna),
                        // Alternativa na segunda perna de BRT da
                        // mesma estacao tambem nao paga de novo.
                        indicePerna > 0 && MesmaEstacaoBrt(
                            pernas[indicePerna - 1], perna)
                            ? 0m : TarifaDe(perna),
                        ParadasDe(perna), AntesDe(perna),
                        ParadasAntesDe(perna))).ToArray())
                .ToArray();
            rotas.Add(MontarRotaPernas(origem, destino, pernas,
                DistanciasTrocaDaOpcao(escolhida),
                escolhida.TempoTotalMinutos,
                pernas.Select(GeometriaDe).ToArray(),
                pernas.Select(TarifaDe).ToArray(),
                pernas.Select(ParadasDe).ToArray(),
                escolhida.LinhasPreferidasAtendidas, alternativas,
                pernas.Select(AntesDe).ToArray(),
                pernas.Select(ParadasAntesDe).ToArray(),
                escolhida.Caminhada));
        }
        return Resposta(rotas, null, opcoes);
    }

    private static string MotivoSemRota(OpcoesRotas opcoes)
    {
        var forcadas = opcoes.Forcadas.Count == 0 ? ""
            : $" usando as linhas forçadas ({string.Join(", ", opcoes.Forcadas.Select(x => x.Original))}) na ordem";
        return opcoes.MaximoBaldeacoes switch
        {
            0 => $"Nenhuma linha direta liga as paradas próximas da origem às do destino neste sentido, com os modais permitidos{forcadas}.",
            1 => $"Nenhuma linha direta nem combinação com uma baldeação liga as paradas próximas da origem às do destino neste sentido, com os modais permitidos{forcadas}.",
            2 => $"Nenhuma linha direta nem combinação com até duas baldeações liga as paradas próximas da origem às do destino neste sentido, com os modais permitidos{forcadas}.",
            _ => $"Nenhuma cadeia com as linhas forçadas na ordem liga as paradas próximas da origem às do destino neste sentido, com os modais permitidos{forcadas}."
        };
    }

    // Pernas de qualquer opcao, na ordem, para montar a resposta
    // sem ramo por tipo de rota.
    internal static PernaCandidata[] PernasDaOpcao(OpcaoRota opcao)
    {
        if (opcao.CadeiaForcada is { } cadeia)
            return cadeia.Pernas.ToArray();
        if (opcao.Direta is { } direta)
            return [new(direta.Embarque, direta.Desembarque,
                direta.ParadaEmbarque, direta.ParadaDesembarque,
                direta.DistanciaViagemMetros)];
        if (opcao.Baldeacao is { } baldeacao)
            return [baldeacao.Primeira, baldeacao.Segunda];
        var duas = opcao.DuasBaldeacoes!;
        return [duas.Primeira, duas.Segunda, duas.Terceira];
    }

    private static double[] DistanciasTrocaDaOpcao(OpcaoRota opcao)
    {
        if (opcao.CadeiaForcada is { } cadeia)
            return cadeia.DistanciasTrocaMetros.ToArray();
        if (opcao.Baldeacao is { } baldeacao)
            return [baldeacao.DistanciaTrocaMetros];
        if (opcao.DuasBaldeacoes is { } duas)
            return [duas.DistanciaTroca1Metros, duas.DistanciaTroca2Metros];
        return [];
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
        string ordenacao = "tempo",
        IReadOnlyList<LinhaEspecificada>? linhasPrioritarias = null)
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
            : x.TempoTotalMinutos - BonusLinhaPreferidaMinutos
                * (LinhaPrioritaria(x.Embarque, linhasPrioritarias) ? 1 : 0);
        return candidatas
            .GroupBy(x => (x.Embarque.LinhaId, x.Embarque.SentidoId))
            .Select(g => g.OrderBy(Criterio)
                .ThenBy(x => x.TempoTotalMinutos)
                .ThenBy(x => x.Embarque.LinhaCodigo, StringComparer.Ordinal).First())
            .OrderBy(Criterio)
            .ThenBy(x => x.TempoTotalMinutos)
            .ThenBy(x => x.Embarque.LinhaCodigo, StringComparer.Ordinal)
            .LimitarPoolEquivalentes(PoolDiretas, x =>
                ChaveEstrutura([new(x.Embarque, x.Desembarque,
                    x.ParadaEmbarque, x.ParadaDesembarque,
                    x.DistanciaViagemMetros)]))
            .ToArray();
    }

    // Padroes que podem ser a primeira ou a ultima perna: melhor
    // embarque/desembarque de cada padrao nas paradas proximas, no
    // maximo duas variantes por linha e sentido, cota por modal e
    // teto por lado preenchido pela caminhada. Quem embarca longe
    // da baldeacao (a direta continua usando todas as paradas).
    internal static IReadOnlyDictionary<Guid, (OcorrenciaCandidata Ocorrencia, ParadaProxima Parada)>
        PadroesDoLado(
            IReadOnlyList<ParadaProxima> paradas,
            IReadOnlyList<OcorrenciaCandidata> ocorrencias,
            IReadOnlySet<string>? modaisPermitidos = null,
            IReadOnlyList<LinhaEspecificada>? linhasPrioritarias = null)
    {
        var paradaPorId = paradas.ToDictionary(x => x.ParadaId);
        var melhores = ocorrencias
            .Where(x => paradaPorId.ContainsKey(x.ParadaId)
                && (modaisPermitidos is null
                    || modaisPermitidos.Contains(ModalChave(x.ModalNome))))
            .GroupBy(x => x.PadraoVersaoId)
            .Select(g => g.OrderBy(x => paradaPorId[x.ParadaId].DistanciaMetros)
                .ThenBy(x => x.Ordem).First())
            // Linha preferida/forcada entra na frente da fila do
            // modal dela, senao o teto de padroes expulsa justamente
            // a linha que a pessoa pediu.
            .OrderBy(x => LinhaPrioritaria(x, linhasPrioritarias) ? 0 : 1)
            .ThenBy(x => paradaPorId[x.ParadaId].DistanciaMetros)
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

    // Material dos dois lados da baldeacao, lido uma vez e
    // reaproveitado pela busca de uma e de duas trocas.
    internal sealed record ContextoBaldeacao(
        IReadOnlyDictionary<Guid, (OcorrenciaCandidata Ocorrencia, ParadaProxima Parada)> Embarques,
        IReadOnlyDictionary<Guid, (OcorrenciaCandidata Ocorrencia, ParadaProxima Parada)> Desembarques,
        IReadOnlyList<OcorrenciaTroca> OcorrenciasA,
        IReadOnlyList<OcorrenciaTroca> OcorrenciasB);

    private async Task<ContextoBaldeacao?> PrepararContextoBaldeacaoAsync(
        IReadOnlyList<ParadaProxima> paradasOrigem,
        IReadOnlyList<ParadaProxima> paradasDestino,
        IReadOnlyList<OcorrenciaCandidata> ocorrencias, OpcoesRotas opcoes,
        CancellationToken ct)
    {
        var embarques = PadroesDoLado(paradasOrigem, ocorrencias,
            opcoes.ModaisPermitidos, opcoes.Prioritarias);
        var desembarques = PadroesDoLado(paradasDestino, ocorrencias,
            opcoes.ModaisPermitidos, opcoes.Prioritarias);
        if (embarques.Count == 0 || desembarques.Count == 0) return null;
        var ocorrenciasA = await OcorrenciasDosPadroesAsync(
            embarques.Keys.ToArray(), ct);
        var ocorrenciasB = await OcorrenciasDosPadroesAsync(
            desembarques.Keys.ToArray(), ct);
        return new(embarques, desembarques, ocorrenciasA, ocorrenciasB);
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
                x.Parada.Nome, x.Parada.Localizacao.Y, x.Parada.Localizacao.X,
                x.Parada.ParadaPaiId))
            .ToListAsync(ct);

    // Uma entrada de troca: a perna pronta de um lado, com o tempo
    // parcial dela (sem a outra perna nem a troca).
    internal sealed record EntradaTroca(PernaCandidata Perna, double TempoParcial);

    // Troca longe demais da reta origem-destino e desvio, nao
    // baldeacao: corta antes de parear.
    private static Func<double, double, bool> PertoDaReta(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino)
    {
        var limiteDesvio = DistanciaMetros(origem.Latitude, origem.Longitude,
            destino.Latitude, destino.Longitude) * 1.3 + 2000;
        return (latitude, longitude) =>
            DistanciaMetros(origem.Latitude, origem.Longitude, latitude, longitude)
                <= limiteDesvio
            && DistanciaMetros(destino.Latitude, destino.Longitude, latitude, longitude)
                <= limiteDesvio;
    }

    // Primeiras pernas prontas ate cada ponto de troca possivel,
    // com dominancia por parada+linha+sentido e teto. Linha
    // prioritaria desconta o bonus no corte, para nao ser expulsa
    // do teto por perna curta demais.
    internal static List<EntradaTroca> EntradasPrimeiraPerna(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        IReadOnlyDictionary<Guid, (OcorrenciaCandidata Ocorrencia, ParadaProxima Parada)> embarques,
        IReadOnlyList<OcorrenciaTroca> ocorrenciasA,
        IReadOnlySet<string>? modaisPermitidos = null,
        IReadOnlyList<LinhaEspecificada>? linhasPrioritarias = null)
    {
        bool ModalOk(OcorrenciaCandidata x) => modaisPermitidos is null
            || modaisPermitidos.Contains(ModalChave(x.ModalNome));
        var pertoDaReta = PertoDaReta(origem, destino);
        var entradas = new List<EntradaTroca>();
        foreach (var troca in ocorrenciasA
            .GroupBy(x => (x.Ocorrencia.PadraoVersaoId, x.Ocorrencia.ParadaId))
            .Select(g => g.OrderBy(x => x.Ocorrencia.Ordem).First()))
        {
            if (!ModalOk(troca.Ocorrencia)
                || !embarques.TryGetValue(troca.Ocorrencia.PadraoVersaoId, out var embarque)
                || !ModalOk(embarque.Ocorrencia)
                || troca.Ocorrencia.Ordem <= embarque.Ocorrencia.Ordem
                || troca.Ocorrencia.ParadaId == embarque.Ocorrencia.ParadaId
                || !pertoDaReta(troca.Latitude, troca.Longitude)) continue;
            var paradaTroca = ParadaDaTroca(troca);
            var distancia = DistanciaViagem(embarque.Ocorrencia, troca.Ocorrencia,
                embarque.Parada, paradaTroca);
            if (distancia < DistanciaMinimaPernaMetros) continue;
            entradas.Add(new(new(embarque.Ocorrencia, troca.Ocorrencia,
                    embarque.Parada, paradaTroca, distancia),
                TempoCaminhada(embarque.Parada.DistanciaMetros)
                    + EsperaModal(ModalChave(embarque.Ocorrencia.ModalNome))
                    + distancia / VelocidadeModal(ModalChave(embarque.Ocorrencia.ModalNome))));
        }
        return entradas
            .GroupBy(x => (x.Perna.ParadaDesembarque.ParadaId,
                x.Perna.Embarque.LinhaId, x.Perna.Embarque.SentidoId))
            .Select(g => g.OrderBy(x => x.TempoParcial).First())
            .OrderBy(x => x.TempoParcial - BonusLinhaPreferidaMinutos
                * (LinhaPrioritaria(x.Perna.Embarque, linhasPrioritarias) ? 1 : 0))
            .Take(LimiteEntradasTroca).ToList();
    }

    // Ultimas pernas prontas de cada ponto de troca possivel ate o
    // destino, mesma dominancia e teto da primeira.
    internal static List<EntradaTroca> EntradasUltimaPerna(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        IReadOnlyDictionary<Guid, (OcorrenciaCandidata Ocorrencia, ParadaProxima Parada)> desembarques,
        IReadOnlyList<OcorrenciaTroca> ocorrenciasB,
        IReadOnlySet<string>? modaisPermitidos = null,
        IReadOnlyList<LinhaEspecificada>? linhasPrioritarias = null)
    {
        bool ModalOk(OcorrenciaCandidata x) => modaisPermitidos is null
            || modaisPermitidos.Contains(ModalChave(x.ModalNome));
        var pertoDaReta = PertoDaReta(origem, destino);
        var entradas = new List<EntradaTroca>();
        foreach (var troca in ocorrenciasB
            .GroupBy(x => (x.Ocorrencia.PadraoVersaoId, x.Ocorrencia.ParadaId))
            .Select(g => g.OrderByDescending(x => x.Ocorrencia.Ordem).First()))
        {
            if (!ModalOk(troca.Ocorrencia)
                || !desembarques.TryGetValue(troca.Ocorrencia.PadraoVersaoId, out var desembarque)
                || !ModalOk(desembarque.Ocorrencia)
                || troca.Ocorrencia.Ordem >= desembarque.Ocorrencia.Ordem
                || troca.Ocorrencia.ParadaId == desembarque.Ocorrencia.ParadaId
                || !pertoDaReta(troca.Latitude, troca.Longitude)) continue;
            var paradaTroca = ParadaDaTroca(troca);
            var distancia = DistanciaViagem(troca.Ocorrencia, desembarque.Ocorrencia,
                paradaTroca, desembarque.Parada);
            if (distancia < DistanciaMinimaPernaMetros) continue;
            entradas.Add(new(new(troca.Ocorrencia, desembarque.Ocorrencia,
                    paradaTroca, desembarque.Parada, distancia),
                EsperaModal(ModalChave(troca.Ocorrencia.ModalNome))
                    + distancia / VelocidadeModal(ModalChave(troca.Ocorrencia.ModalNome))
                    + TempoCaminhada(desembarque.Parada.DistanciaMetros)));
        }
        return entradas
            .GroupBy(x => (x.Perna.ParadaEmbarque.ParadaId,
                x.Perna.Embarque.LinhaId, x.Perna.Embarque.SentidoId))
            .Select(g => g.OrderBy(x => x.TempoParcial).First())
            .OrderBy(x => x.TempoParcial - BonusLinhaPreferidaMinutos
                * (LinhaPrioritaria(x.Perna.Embarque, linhasPrioritarias) ? 1 : 0))
            .Take(LimiteEntradasTroca).ToList();
    }

    // Grade geografica de celulas maiores que o raio de troca
    // (0,005 grau ~ 512 m de longitude no Rio), para parear so
    // paradas vizinhas sem combinatoria aberta no Centro denso.
    private static Dictionary<(long, long), List<T>> GradeParadas<T>(
        IEnumerable<T> itens, Func<T, (double Latitude, double Longitude)> ponto)
    {
        var grade = new Dictionary<(long, long), List<T>>();
        foreach (var item in itens)
        {
            var (latitude, longitude) = ponto(item);
            var chave = CelulaGrade(latitude, longitude);
            if (!grade.TryGetValue(chave, out var lista)) grade[chave] = lista = [];
            lista.Add(item);
        }
        return grade;
    }

    private static (long, long) CelulaGrade(double latitude, double longitude) =>
        ((long)Math.Floor(latitude / 0.005), (long)Math.Floor(longitude / 0.005));

    private static IEnumerable<T> VizinhosGrade<T>(
        Dictionary<(long, long), List<T>> grade, double latitude, double longitude)
    {
        var (celulaLat, celulaLng) = CelulaGrade(latitude, longitude);
        for (var dLat = -1; dLat <= 1; dLat++)
        for (var dLng = -1; dLng <= 1; dLng++)
            if (grade.TryGetValue((celulaLat + dLat, celulaLng + dLng), out var itens))
                foreach (var item in itens) yield return item;
    }

    private static double DistanciaTroca(ParadaProxima a, ParadaProxima b) =>
        a.ParadaId == b.ParadaId ? 0
            : DistanciaMetros(a.Latitude, a.Longitude, b.Latitude, b.Longitude);

    // Nome da estacao sem a plataforma: corta o sufixo depois de
    // "::" ("Terminal Alvorada :: Plataforma A16" vira "alvorada"),
    // tira acento/caixa, palavras genericas e o codigo da
    // plataforma solto no fim ("Alvorada A18" vira "alvorada").
    // Nome so de plataforma ou generico vira vazio e nao casa
    // com nada pelo nome; quem casa ai e o ParadaPaiId.
    internal static string NormalizarNomeEstacao(string? nome)
    {
        var semPlataforma = (nome ?? "").Split("::")[0];
        var semAcento = new string(semPlataforma
            .Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c)
                != UnicodeCategory.NonSpacingMark)
            .ToArray()).ToLowerInvariant();
        var genericas = new HashSet<string>
        {
            "estacao", "terminal", "intermodal", "plataforma",
            "de", "da", "do", "das", "dos", "e"
        };
        var palavras = semAcento
            .Split([' ', '-', '/', '(', ')', '.', ','],
                StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !genericas.Contains(p)
                && !(p.Length >= 2 && char.IsLetter(p[0])
                    && p[1..].All(char.IsDigit)))
            .ToArray();
        return string.Join(" ", palavras);
    }

    // Chaves da estacao de uma parada: ela mesma (para casar
    // com a plataforma que a aponta como mae), a mae dela e o
    // nome normalizado. Duas paradas com chave em comum sao a
    // mesma estacao.
    internal static HashSet<string> ChavesEstacao(ParadaProxima parada)
    {
        var chaves = new HashSet<string> { "id:" + parada.ParadaId };
        if (parada.ParadaPaiId is { } pai) chaves.Add("id:" + pai);
        var nome = NormalizarNomeEstacao(parada.Nome);
        if (nome.Length > 0) chaves.Add("nome:" + nome);
        return chaves;
    }

    // Teto do casamento so pelo nome: plataforma da mesma
    // estacao fica perto dela; nome igual longe demais e outra
    // parada com o mesmo nome, nao a mesma estacao. Pelo
    // ParadaPaiId nao ha teto: e a estrutura do cadastro.
    internal const double DistanciaMaximaMesmaEstacaoNomeMetros = 2000;

    internal static bool MesmaEstacaoParadas(
        ParadaProxima a, ParadaProxima b)
    {
        if (a.ParadaId == b.ParadaId
            || (a.ParadaPaiId is { } paiA
                && (paiA == b.ParadaPaiId || paiA == b.ParadaId))
            || (b.ParadaPaiId is { } paiB && paiB == a.ParadaId))
            return true;
        var nome = NormalizarNomeEstacao(a.Nome);
        return nome.Length > 0
            && nome == NormalizarNomeEstacao(b.Nome)
            && DistanciaMetros(a.Latitude, a.Longitude,
                b.Latitude, b.Longitude)
                <= DistanciaMaximaMesmaEstacaoNomeMetros;
    }

    // Troca BRT -> BRT dentro da mesma estacao: desce numa
    // plataforma e embarca na outra sem sair da estacao, mesmo
    // que as plataformas estejam alem do raio de troca a pe.
    // So vale entre pernas de BRT; outro modal na mesma
    // estacao continua troca comum, com caminhada, penalidade
    // e tarifa proprias.
    internal static bool MesmaEstacaoBrt(
        PernaCandidata anterior, PernaCandidata seguinte) =>
        ModalChave(anterior.Embarque.ModalNome) == "brt"
        && ModalChave(seguinte.Embarque.ModalNome) == "brt"
        && MesmaEstacaoParadas(anterior.ParadaDesembarque,
            seguinte.ParadaEmbarque);

    // Caminhada e penalidade da troca entre duas pernas: zero
    // na mesma estacao de BRT, o desenho comum nas outras.
    internal static double DistanciaTroca(
        PernaCandidata anterior, PernaCandidata seguinte) =>
        MesmaEstacaoBrt(anterior, seguinte) ? 0
            : DistanciaTroca(anterior.ParadaDesembarque,
                seguinte.ParadaEmbarque);

    internal static double PenalidadeTroca(
        PernaCandidata anterior, PernaCandidata seguinte) =>
        MesmaEstacaoBrt(anterior, seguinte) ? 0 : PenalidadeTrocaMinutos;

    // Tarifa efetiva de cada perna: a segunda perna de BRT da
    // mesma estacao nao paga de novo (integracao dentro da
    // estacao). Tarifa desconhecida continua desconhecida nas
    // outras pernas e o total continua null se alguma faltar.
    internal static decimal?[] TarifasEfetivas(
        IReadOnlyList<PernaCandidata> pernas,
        IReadOnlyList<decimal?> tarifas) =>
        tarifas.Select((tarifa, i) =>
            i > 0 && i < pernas.Count
                && MesmaEstacaoBrt(pernas[i - 1], pernas[i])
                ? 0m : tarifa).ToArray();

    // Indice das paradas de embarque/desembarque de BRT pela
    // chave da estacao, para parear a troca da mesma estacao
    // alem do raio geografico sem combinatoria aberta: a grade
    // continua cuidando das vizinhas e o indice so acrescenta
    // as plataformas da mesma estacao.
    internal static Dictionary<string, List<T>> IndiceEstacoes<T>(
        IEnumerable<T> itens, Func<T, ParadaProxima> parada,
        Func<T, bool> ehBrt)
    {
        var indice = new Dictionary<string, List<T>>();
        foreach (var item in itens.Where(ehBrt))
            foreach (var chave in ChavesEstacao(parada(item)))
            {
                if (!indice.TryGetValue(chave, out var lista))
                    indice[chave] = lista = [];
                lista.Add(item);
            }
        return indice;
    }

    // Candidatos de troca de uma parada: vizinhos da grade
    // geografica mais as plataformas da mesma estacao do
    // indice, sem repetir parada.
    internal static IEnumerable<T> CandidatosTroca<T>(
        Dictionary<(long, long), List<T>> grade,
        Dictionary<string, List<T>> indiceEstacoes,
        ParadaProxima parada, Func<T, ParadaProxima> paradaDe)
    {
        var vistas = new HashSet<Guid>();
        foreach (var item in VizinhosGrade(grade,
            parada.Latitude, parada.Longitude))
            if (vistas.Add(paradaDe(item).ParadaId)) yield return item;
        foreach (var chave in ChavesEstacao(parada))
            if (indiceEstacoes.TryGetValue(chave, out var itens))
                foreach (var item in itens)
                    if (vistas.Add(paradaDe(item).ParadaId))
                        yield return item;
    }

    internal static IReadOnlyList<CandidataBaldeacao> CombinarBaldeacao(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        IReadOnlyDictionary<Guid, (OcorrenciaCandidata Ocorrencia, ParadaProxima Parada)> embarques,
        IReadOnlyDictionary<Guid, (OcorrenciaCandidata Ocorrencia, ParadaProxima Parada)> desembarques,
        IReadOnlyList<OcorrenciaTroca> ocorrenciasA,
        IReadOnlyList<OcorrenciaTroca> ocorrenciasB,
        IReadOnlySet<string>? modaisPermitidos = null,
        string ordenacao = "tempo",
        IReadOnlyList<LinhaEspecificada>? linhasPrioritarias = null)
    {
        var entradasA = EntradasPrimeiraPerna(origem, destino, embarques,
            ocorrenciasA, modaisPermitidos, linhasPrioritarias);
        var entradasB = EntradasUltimaPerna(origem, destino, desembarques,
            ocorrenciasB, modaisPermitidos, linhasPrioritarias);
        if (entradasA.Count == 0 || entradasB.Count == 0) return [];

        // Pareia paradas, nao entradas: so paradas iguais ou a ate
        // RaioTrocaMetros viram combinacao de entradas.
        var paradasB = entradasB
            .GroupBy(x => x.Perna.ParadaEmbarque.ParadaId)
            .Select(g => (Parada: g.First().Perna.ParadaEmbarque, Entradas: g.ToArray()))
            .ToArray();
        var grade = GradeParadas(paradasB,
            x => (x.Parada.Latitude, x.Parada.Longitude));
        var indiceEstacoes = IndiceEstacoes(paradasB, x => x.Parada,
            x => x.Entradas.Any(e =>
                ModalChave(e.Perna.Embarque.ModalNome) == "brt"));

        var melhores = new Dictionary<(Guid, Guid, Guid, Guid), CandidataBaldeacao>();
        foreach (var grupoA in entradasA.GroupBy(x => x.Perna.ParadaDesembarque.ParadaId))
        {
            var paradaA = grupoA.First().Perna.ParadaDesembarque;
            foreach (var (paradaB, entradasDaParada) in CandidatosTroca(
                grade, indiceEstacoes, paradaA, x => x.Parada))
            {
                foreach (var entradaA in grupoA)
                foreach (var entradaB in entradasDaParada)
                {
                    var primeira = entradaA.Perna;
                    var segunda = entradaB.Perna;
                    // Mesma linha dos dois lados e direta disfarcada
                    // (ou troca a toa): nao entra.
                    if (primeira.Embarque.LinhaId == segunda.Embarque.LinhaId)
                        continue;
                    // Mesma estacao de BRT pareia alem do raio de
                    // troca, com caminhada e penalidade zero.
                    var distanciaTroca = DistanciaTroca(primeira, segunda);
                    if (distanciaTroca > RaioTrocaMetros) continue;
                    var tempo = entradaA.TempoParcial
                        + PenalidadeTroca(primeira, segunda)
                        + TempoCaminhada(distanciaTroca)
                        + entradaB.TempoParcial;
                    var chave = (primeira.Embarque.LinhaId, primeira.Embarque.SentidoId,
                        segunda.Embarque.LinhaId, segunda.Embarque.SentidoId);
                    var candidata = new CandidataBaldeacao(
                        primeira, segunda, distanciaTroca, tempo);
                    if (melhores.TryGetValue(chave, out var atual)
                        && CriterioBaldeacao(atual, ordenacao, linhasPrioritarias)
                            <= CriterioBaldeacao(candidata, ordenacao, linhasPrioritarias))
                        continue;
                    melhores[chave] = candidata;
                }
            }
        }
        return melhores.Values
            .OrderBy(x => CriterioBaldeacao(x, ordenacao, linhasPrioritarias))
            .ThenBy(x => x.TempoTotalMinutos)
            .ThenBy(x => x.Primeira.Embarque.LinhaCodigo, StringComparer.Ordinal)
            .ThenBy(x => x.Segunda.Embarque.LinhaCodigo, StringComparer.Ordinal)
            .LimitarPoolEquivalentes(PoolBaldeacoes, x =>
                ChaveEstrutura([x.Primeira, x.Segunda]))
            .ToArray();
    }

    internal static double CriterioBaldeacao(
        CandidataBaldeacao x, string ordenacao,
        IReadOnlyList<LinhaEspecificada>? linhasPrioritarias = null) =>
        ordenacao == "caminhada"
            ? x.Primeira.ParadaEmbarque.DistanciaMetros + x.DistanciaTrocaMetros
                + x.Segunda.ParadaDesembarque.DistanciaMetros
            : x.TempoTotalMinutos - BonusLinhaPreferidaMinutos
                * PernasPrioritarias([x.Primeira, x.Segunda], linhasPrioritarias);

    private static (int Pernas, string[] Atendidas) PreferenciaDe(
        IReadOnlyList<PernaCandidata> pernas, OpcoesRotas? opcoes)
    {
        if (opcoes is null || opcoes.Preferidas.Count == 0) return (0, []);
        var atendidas = opcoes.Preferidas
            .Where(pedida => pernas.Any(
                perna => LinhaCasa(pedida, perna.Embarque)))
            .Select(x => x.Original).ToArray();
        return (PernasPrioritarias(pernas, opcoes.Preferidas), atendidas);
    }

    internal static OpcaoRota OpcaoDe(
        Candidata direta, decimal? tarifa, OpcoesRotas? opcoes = null)
    {
        var perna = new PernaCandidata(direta.Embarque, direta.Desembarque,
            direta.ParadaEmbarque, direta.ParadaDesembarque,
            direta.DistanciaViagemMetros);
        var (pernasPreferidas, atendidas) = PreferenciaDe([perna], opcoes);
        return new(direta, null, ModalChave(direta.Embarque.ModalNome),
            direta.TempoTotalMinutos,
            (direta.ParadaEmbarque.DistanciaMetros
                + direta.ParadaDesembarque.DistanciaMetros)
                * FatorCaminhadaLinhaReta,
            0, tarifa, direta.Embarque.LinhaCodigo)
        {
            PernasPreferidas = pernasPreferidas,
            LinhasPreferidasAtendidas = atendidas,
            TarifasPernas = [tarifa]
        };
    }

    internal static OpcaoRota OpcaoDe(
        CandidataBaldeacao baldeacao, decimal? tarifaPrimeira,
        decimal? tarifaSegunda, OpcoesRotas? opcoes = null)
    {
        var efetivas = TarifasEfetivas(
            [baldeacao.Primeira, baldeacao.Segunda],
            [tarifaPrimeira, tarifaSegunda]);
        tarifaPrimeira = efetivas[0];
        tarifaSegunda = efetivas[1];
        var (pernasPreferidas, atendidas) = PreferenciaDe(
            [baldeacao.Primeira, baldeacao.Segunda], opcoes);
        return new(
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
                + baldeacao.Segunda.Embarque.LinhaCodigo)
        {
            PernasPreferidas = pernasPreferidas,
            LinhasPreferidasAtendidas = atendidas,
            TarifasPernas = [tarifaPrimeira, tarifaSegunda]
        };
    }

    internal static OpcaoRota OpcaoDe(
        CandidataDuasBaldeacoes duas, decimal? tarifaPrimeira,
        decimal? tarifaSegunda, decimal? tarifaTerceira,
        OpcoesRotas? opcoes = null)
    {
        var pernas = new[] { duas.Primeira, duas.Segunda, duas.Terceira };
        var efetivas = TarifasEfetivas(pernas,
            [tarifaPrimeira, tarifaSegunda, tarifaTerceira]);
        tarifaPrimeira = efetivas[0];
        tarifaSegunda = efetivas[1];
        tarifaTerceira = efetivas[2];
        var (pernasPreferidas, atendidas) = PreferenciaDe(pernas, opcoes);
        return new(
            null, null,
            string.Join("+", pernas.Select(
                x => ModalChave(x.Embarque.ModalNome))),
            duas.TempoTotalMinutos,
            (duas.Primeira.ParadaEmbarque.DistanciaMetros
                + duas.DistanciaTroca1Metros + duas.DistanciaTroca2Metros
                + duas.Terceira.ParadaDesembarque.DistanciaMetros)
                * FatorCaminhadaLinhaReta,
            2,
            tarifaPrimeira is not null && tarifaSegunda is not null
                && tarifaTerceira is not null
                ? tarifaPrimeira + tarifaSegunda + tarifaTerceira : null,
            string.Join(" + ", pernas.Select(x => x.Embarque.LinhaCodigo)))
        {
            DuasBaldeacoes = duas,
            PernasPreferidas = pernasPreferidas,
            LinhasPreferidasAtendidas = atendidas,
            TarifasPernas = [tarifaPrimeira, tarifaSegunda, tarifaTerceira]
        };
    }

    // Opcao da cadeia forcada completa, mesmo desenho das
    // outras: assinatura com todos os modais, caminhada das
    // pontas e das trocas, tarifa soma das pernas (null se
    // alguma nao tiver tarifa).
    internal static OpcaoRota OpcaoDe(
        CandidataCadeiaForcada cadeia,
        IReadOnlyList<decimal?> tarifasPernas, OpcoesRotas? opcoes = null)
    {
        var pernas = cadeia.Pernas;
        tarifasPernas = TarifasEfetivas(pernas, tarifasPernas);
        var (pernasPreferidas, atendidas) = PreferenciaDe(pernas, opcoes);
        return new(
            null, null,
            string.Join("+", pernas.Select(
                x => ModalChave(x.Embarque.ModalNome))),
            cadeia.TempoTotalMinutos,
            (pernas[0].ParadaEmbarque.DistanciaMetros
                + cadeia.DistanciasTrocaMetros.Sum()
                + pernas[^1].ParadaDesembarque.DistanciaMetros)
                * FatorCaminhadaLinhaReta,
            pernas.Count - 1,
            tarifasPernas.All(x => x is not null)
                ? tarifasPernas.Sum(x => x!.Value) : null,
            string.Join(" + ", pernas.Select(x => x.Embarque.LinhaCodigo)))
        {
            CadeiaForcada = cadeia,
            PernasPreferidas = pernasPreferidas,
            LinhasPreferidasAtendidas = atendidas,
            TarifasPernas = tarifasPernas
        };
    }

    // Comparador da ordenacao escolhida; tempo desempata sempre e
    // tarifa desconhecida vai por ultimo no valor, nunca como zero.
    // No tempo, perna preferida desconta o bonus do criterio (o
    // tempo exibido nao muda); nas outras ordenacoes, mais pernas
    // preferidas desempata antes do tempo.
    internal static int CompararOpcoes(
        OpcaoRota a, OpcaoRota b, string ordenacao)
    {
        var primario = ordenacao switch
        {
            "caminhada" => a.CaminhadaMetros.CompareTo(b.CaminhadaMetros),
            "valor" => (a.Tarifa is null, a.Tarifa ?? 0m)
                .CompareTo((b.Tarifa is null, b.Tarifa ?? 0m)),
            "trocas" => a.Trocas.CompareTo(b.Trocas),
            _ => a.TempoCriterio.CompareTo(b.TempoCriterio)
        };
        if (primario != 0) return primario;
        var preferidas = b.PernasPreferidas.CompareTo(a.PernasPreferidas);
        if (preferidas != 0) return preferidas;
        var tempo = a.TempoCriterio.CompareTo(b.TempoCriterio);
        if (tempo != 0) return tempo;
        var assinatura = string.CompareOrdinal(a.Assinatura, b.Assinatura);
        return assinatura != 0 ? assinatura
            : string.CompareOrdinal(a.LinhaCodigo, b.LinhaCodigo);
    }

    // Estrutura da opcao sem a linha: modal, embarque e
    // desembarque de cada perna, na ordem. Duas opcoes com a
    // mesma estrutura sao a mesma viagem mudando so a linha de
    // alguma perna (ex.: 838/866/SV866/884 entre as mesmas
    // paradas); sentido e tempo de viagem podem diferir e vao
    // na alternativa de cada perna.
    internal static string ChaveEstrutura(
        IReadOnlyList<PernaCandidata> pernas) =>
        string.Join(";", pernas.Select(perna =>
            ModalChave(perna.Embarque.ModalNome)
            + "|" + perna.ParadaEmbarque.ParadaId
            + "|" + perna.ParadaDesembarque.ParadaId));

    // Equivalencia para agrupar na resposta: estrutura igual e
    // tarifa igual em cada perna (tarifa desconhecida so agrupa
    // com desconhecida). Sem pernas (opcao montada a mao em
    // teste), cada codigo e o proprio grupo.
    internal static string ChaveEquivalencia(OpcaoRota opcao)
    {
        if (opcao.Direta is null && opcao.Baldeacao is null
            && opcao.DuasBaldeacoes is null
            && opcao.CadeiaForcada is null)
            return "sem-pernas|" + opcao.Assinatura + "|" + opcao.LinhaCodigo;
        var tarifas = opcao.TarifasPernas.Count > 0
            ? string.Join(";", opcao.TarifasPernas.Select(x =>
                x?.ToString("0.00",
                    System.Globalization.CultureInfo.InvariantCulture)
                ?? "sem-tarifa"))
            : opcao.Tarifa?.ToString("0.00",
                    System.Globalization.CultureInfo.InvariantCulture)
                ?? "sem-tarifa";
        return ChaveEstrutura(PernasDaOpcao(opcao)) + "#" + tarifas;
    }

    // Linhas alternativas de cada perna da representante, tiradas
    // das opcoes equivalentes: melhor opcao de cada outra linha
    // naquela perna, no maximo LimiteAlternativasPorPerna por
    // perna e dentro do orcamento total da resposta. A ordem e a
    // do criterio da busca (equivalentes ja vem ordenadas).
    internal static IReadOnlyList<IReadOnlyList<PernaCandidata>>
        AlternativasPorPerna(OpcaoRota representante, int orcamento)
    {
        var pernas = PernasDaOpcao(representante);
        var resultado = new List<IReadOnlyList<PernaCandidata>>();
        var restante = orcamento;
        for (var i = 0; i < pernas.Length; i++)
        {
            var vistas = new HashSet<Guid> { pernas[i].Embarque.LinhaId };
            var daPerna = new List<PernaCandidata>();
            foreach (var equivalente in representante.Equivalentes)
            {
                if (daPerna.Count >= LimiteAlternativasPorPerna
                    || restante <= 0) break;
                var perna = PernasDaOpcao(equivalente)[i];
                if (!vistas.Add(perna.Embarque.LinhaId)) continue;
                daPerna.Add(perna);
                restante--;
            }
            resultado.Add(daPerna);
        }
        return resultado;
    }

    // Selecao diversa: rodizio entre assinaturas modais (grupos
    // ordenados pela melhor opcao de cada um, criterio escolhido
    // dentro do grupo) ate o limite; a lista final sai ordenada
    // pelo criterio, com a diversidade ja garantida no conjunto.
    internal static IReadOnlyList<OpcaoRota> SelecionarDiversas(
        IReadOnlyList<OpcaoRota> pool, string ordenacao, int limite)
    {
        // Equivalentes viram uma representante so antes do
        // rodizio: 838/866/SV866/884 na mesma estrutura ocupam
        // uma vaga e as outras linhas vao em alternativas por
        // perna, em vez de expulsar estruturas diferentes das
        // vagas ou sumirem cortadas pelo limite.
        var comparador = Comparer<OpcaoRota>.Create((a, b) =>
            CompararOpcoes(a, b, ordenacao));
        pool = pool.GroupBy(ChaveEquivalencia)
            .Select(grupo =>
            {
                var ordenadas = grupo.OrderBy(x => x, comparador).ToArray();
                return ordenadas[0] with
                {
                    Equivalentes = ordenadas.Skip(1)
                        .Take(LimiteEquivalentesPorEstruturaPool).ToArray()
                };
            }).ToArray();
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
        ParadaId = troca.Ocorrencia.ParadaId,
        ParadaPaiId = troca.ParadaPaiId, Nome = troca.ParadaNome,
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

    private static double[][] GeometriaDaPerna(
        PernaCandidata perna, double[][]? geometria) =>
        geometria is { Length: >= 2 } ? geometria
            : [[perna.ParadaEmbarque.Latitude,
                perna.ParadaEmbarque.Longitude],
               [perna.ParadaDesembarque.Latitude,
                perna.ParadaDesembarque.Longitude]];

    private static PernaRotaResposta MontarPerna(
        PernaCandidata perna, double[][]? geometria, decimal? tarifa,
        IReadOnlyList<ParadaRotaResposta>? paradas,
        IReadOnlyList<AlternativaPernaRotaResposta>? alternativas = null,
        double[][]? geometriaAntesEmbarque = null,
        IReadOnlyList<ParadaRotaResposta>? paradasAntesEmbarque = null)
    {
        var modal = ModalChave(perna.Embarque.ModalNome);
        return new(perna.Embarque.LinhaCodigo, perna.Embarque.LinhaNome,
            perna.Embarque.SentidoNome, modal,
            RespostaParada(perna.ParadaEmbarque, perna.Embarque),
            RespostaParada(perna.ParadaDesembarque, perna.Desembarque),
            Arredondar(perna.DistanciaViagemMetros
                / VelocidadeModal(modal)),
            Arredondar(perna.DistanciaViagemMetros), tarifa,
            paradas ?? [], GeometriaDaPerna(perna, geometria))
        {
            LinhaNomeExibicao = NomeExibicaoLinha(modal,
                perna.Embarque.LinhaCodigo, perna.Embarque.LinhaNome),
            TempoEsperaMinutos = Arredondar(EsperaModal(modal)),
            Alternativas = alternativas ?? [],
            GeometriaAntesEmbarque = geometriaAntesEmbarque is
                { Length: >= 2 } ? geometriaAntesEmbarque : [],
            ParadasAntesEmbarque = paradasAntesEmbarque ?? []
        };
    }

    // Alternativa equivalente da perna: mesmo desenho da perna
    // principal, sem alternativas dentro dela.
    internal static AlternativaPernaRotaResposta MontarAlternativa(
        PernaCandidata perna, double[][]? geometria, decimal? tarifa,
        IReadOnlyList<ParadaRotaResposta>? paradas,
        double[][]? geometriaAntesEmbarque = null,
        IReadOnlyList<ParadaRotaResposta>? paradasAntesEmbarque = null)
    {
        var modal = ModalChave(perna.Embarque.ModalNome);
        return new(perna.Embarque.LinhaCodigo, perna.Embarque.LinhaNome,
            NomeExibicaoLinha(modal, perna.Embarque.LinhaCodigo,
                perna.Embarque.LinhaNome),
            perna.Embarque.SentidoNome, modal,
            RespostaParada(perna.ParadaEmbarque, perna.Embarque),
            RespostaParada(perna.ParadaDesembarque, perna.Desembarque),
            Arredondar(perna.DistanciaViagemMetros
                / VelocidadeModal(modal)),
            Arredondar(EsperaModal(modal)),
            Arredondar(perna.DistanciaViagemMetros), tarifa,
            paradas ?? [], GeometriaDaPerna(perna, geometria))
        {
            GeometriaAntesEmbarque = geometriaAntesEmbarque is
                { Length: >= 2 } ? geometriaAntesEmbarque : [],
            ParadasAntesEmbarque = paradasAntesEmbarque ?? []
        };
    }

    private static EtapaRotaResposta EtapaCaminhada(
        string descricao, ParadaProxima de, ParadaProxima para,
        double distanciaLinhaRetaMetros,
        CaminhadaRealService.TrechoCaminhada? real = null,
        bool acessoNoDestino = false)
    {
        // Sem tracado real, a reta termina no acesso da
        // estacao quando ele foi a ponta do trecho, nao na
        // plataforma dentro da via.
        var pontoDe = !acessoNoDestino
                && real is { AcessoLatitude: { } latDe,
                    AcessoLongitude: { } lonDe }
            ? new[] { latDe, lonDe }
            : [de.Latitude, de.Longitude];
        var pontoPara = acessoNoDestino
                && real is { AcessoLatitude: { } latPara,
                    AcessoLongitude: { } lonPara }
            ? new[] { latPara, lonPara }
            : [para.Latitude, para.Longitude];
        return new(
            "caminhada", descricao,
            Arredondar(real?.TempoMinutos
                ?? TempoCaminhada(distanciaLinhaRetaMetros)),
            Arredondar(real?.DistanciaMetros
                ?? distanciaLinhaRetaMetros
                    * FatorCaminhadaLinhaReta),
            real is { Geometria.Length: >= 2 }
                ? real.Geometria
                : [pontoDe, pontoPara]);
    }

    // " pelo Acesso C da estacao ..." quando a ponta do
    // trecho foi a entrada/saida mapeada da estacao.
    private static string ViaAcesso(
        CaminhadaRealService.TrechoCaminhada? trecho) =>
        trecho?.AcessoNome is { Length: > 0 } nome
            ? $" pelo {nome}" : "";

    // Rotulo honesto do trecho a pe: rua real do OSRM ou reta
    // estimada, para a tela nao vender precisao que nao tem.
    private static string RotuloCaminhada(
        CaminhadaRealService.TrechoCaminhada? real) =>
        real is null
            ? "estimada em linha reta, sem caminho real"
            : "pelas ruas, caminho real";

    private static EtapaRotaResposta EtapaEspera(ParadaProxima parada, string modalChave = "onibus") => new(
        "espera",
        $"Espera assumida de {EsperaModal(modalChave):0.#} min em {parada.Nome} (estimativa por modal, sem tempo real nesta medição).",
        Arredondar(EsperaModal(modalChave)), 0,
        [[parada.Latitude, parada.Longitude]]);

    private static EtapaRotaResposta EtapaViagem(PernaRotaResposta perna) => new(
        "viagem",
        $"{perna.LinhaNomeExibicao} sentido {perna.SentidoNome}, de {perna.Embarque.Nome} até {perna.Desembarque.Nome}. Tempo estimado pela velocidade típica do modal.",
        perna.TempoViagemMinutos, perna.DistanciaViagemMetros, perna.Geometria);

    internal static RotaDiretaResposta MontarRota(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        Candidata candidata, double[][]? geometriaViagem, decimal? tarifa,
        IReadOnlyList<ParadaRotaResposta>? paradas = null) =>
        MontarRotaPernas(origem, destino,
            [new(candidata.Embarque, candidata.Desembarque,
                candidata.ParadaEmbarque, candidata.ParadaDesembarque,
                candidata.DistanciaViagemMetros)],
            [], candidata.TempoTotalMinutos, [geometriaViagem], [tarifa],
            [paradas ?? []]);

    internal static RotaDiretaResposta MontarRotaBaldeacao(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        CandidataBaldeacao candidata,
        double[][]? geometriaPrimeira, double[][]? geometriaSegunda,
        decimal? tarifaPrimeira, decimal? tarifaSegunda,
        IReadOnlyList<ParadaRotaResposta>? paradasPrimeira = null,
        IReadOnlyList<ParadaRotaResposta>? paradasSegunda = null) =>
        MontarRotaPernas(origem, destino,
            [candidata.Primeira, candidata.Segunda],
            [candidata.DistanciaTrocaMetros], candidata.TempoTotalMinutos,
            [geometriaPrimeira, geometriaSegunda],
            [tarifaPrimeira, tarifaSegunda],
            [paradasPrimeira ?? [], paradasSegunda ?? []]);

    // Monta a resposta de 1 a 6 pernas com o mesmo desenho:
    // caminhada, e por perna espera + viagem, com etapa de
    // baldeacao entre pernas vizinhas e caminhada no fim. Campos
    // antigos somam as pernas; trocas traz cada troca e troca
    // continua sendo a primeira.
    internal static RotaDiretaResposta MontarRotaPernas(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        IReadOnlyList<PernaCandidata> pernasCandidatas,
        IReadOnlyList<double> distanciasTrocaMetros, double tempoTotalMinutos,
        IReadOnlyList<double[][]?> geometrias,
        IReadOnlyList<decimal?> tarifas,
        IReadOnlyList<IReadOnlyList<ParadaRotaResposta>> paradasPorPerna,
        IReadOnlyList<string>? linhasPreferidasAtendidas = null,
        IReadOnlyList<IReadOnlyList<AlternativaPernaRotaResposta>>?
            alternativasPorPerna = null,
        IReadOnlyList<double[][]>? geometriasAntesEmbarque = null,
        IReadOnlyList<IReadOnlyList<ParadaRotaResposta>>?
            paradasAntesPorPerna = null,
        CaminhadaOpcao? caminhada = null)
    {
        // Segunda perna de BRT da mesma estacao nao paga de
        // novo, venha a tarifa crua ou ja ajustada de quem chama.
        tarifas = TarifasEfetivas(pernasCandidatas, tarifas);
        var pernas = pernasCandidatas.Select((perna, i) => MontarPerna(
            perna, geometrias[i], tarifas[i], paradasPorPerna[i],
            alternativasPorPerna is not null
                && i < alternativasPorPerna.Count
                ? alternativasPorPerna[i] : null,
            geometriasAntesEmbarque is not null
                && i < geometriasAntesEmbarque.Count
                ? geometriasAntesEmbarque[i] : null,
            paradasAntesPorPerna is not null
                && i < paradasAntesPorPerna.Count
                ? paradasAntesPorPerna[i] : null)).ToArray();
        var trocas = new List<TrocaRotaResposta>();
        var etapas = new List<EtapaRotaResposta>();
        var origemParada = new ParadaProxima
        {
            Nome = origem.Nome, Latitude = origem.Latitude, Longitude = origem.Longitude
        };
        var destinoParada = new ParadaProxima
        {
            Nome = destino.Nome, Latitude = destino.Latitude, Longitude = destino.Longitude
        };
        etapas.Add(EtapaCaminhada(
            $"Caminhada de {origem.Nome} até {pernasCandidatas[0].ParadaEmbarque.Nome}{ViaAcesso(caminhada?.Inicio)} ({RotuloCaminhada(caminhada?.Inicio)}).",
            origemParada, pernasCandidatas[0].ParadaEmbarque,
            pernasCandidatas[0].ParadaEmbarque.DistanciaMetros,
            caminhada?.Inicio, acessoNoDestino: true));
        for (var i = 0; i < pernas.Length; i++)
        {
            if (i > 0)
            {
                var anterior = pernas[i - 1];
                var atual = pernas[i];
                var paradaTrocaA = pernasCandidatas[i - 1].ParadaDesembarque;
                var paradaTrocaB = pernasCandidatas[i].ParadaEmbarque;
                var mesmaEstacaoBrt = MesmaEstacaoBrt(
                    pernasCandidatas[i - 1], pernasCandidatas[i]);
                var mesmaParada = mesmaEstacaoBrt
                    || paradaTrocaA.ParadaId == paradaTrocaB.ParadaId;
                var penalidade = PenalidadeTroca(
                    pernasCandidatas[i - 1], pernasCandidatas[i]);
                // Mesma estacao de BRT nao tem trecho a pe: nem
                // reta estimada nem refinamento do OSRM entram.
                var trechoTroca = !mesmaEstacaoBrt && caminhada is not null
                        && i - 1 < caminhada.Trocas.Count
                    ? caminhada.Trocas[i - 1] : null;
                var caminhadaTrocaMetros = mesmaEstacaoBrt ? 0
                    : trechoTroca?.DistanciaMetros
                    ?? distanciasTrocaMetros[i - 1]
                        * FatorCaminhadaLinhaReta;
                var tempoCaminhadaTroca = mesmaEstacaoBrt ? 0
                    : trechoTroca?.TempoMinutos
                    ?? TempoCaminhada(distanciasTrocaMetros[i - 1]);
                trocas.Add(new TrocaRotaResposta(
                    anterior.Desembarque, atual.Embarque, mesmaParada,
                    Arredondar(caminhadaTrocaMetros),
                    Arredondar(tempoCaminhadaTroca),
                    Arredondar(EsperaModal(atual.Modal)),
                    Arredondar(penalidade)));
                etapas.Add(new EtapaRotaResposta("baldeacao",
                    mesmaEstacaoBrt
                        ? $"Baldeação na mesma estação ({paradaTrocaA.Nome}): desça de {anterior.LinhaNomeExibicao} e embarque em {atual.LinhaNomeExibicao} sem sair da estação, sem caminhada e sem penalidade de troca; só a espera assumida."
                        : mesmaParada
                        ? $"Baldeação em {paradaTrocaA.Nome}: desça de {anterior.LinhaNomeExibicao} e embarque em {atual.LinhaNomeExibicao} na mesma parada. Penalidade de troca de {PenalidadeTrocaMinutos:0.#} min, além da espera assumida."
                        : $"Baldeação com caminhada de {caminhadaTrocaMetros:0} m ({RotuloCaminhada(trechoTroca)}) de {paradaTrocaA.Nome}{ViaAcesso(trechoTroca)} até {paradaTrocaB.Nome}: desça de {anterior.LinhaNomeExibicao} e embarque em {atual.LinhaNomeExibicao}. Penalidade de troca de {PenalidadeTrocaMinutos:0.#} min, além da espera assumida.",
                    Arredondar(penalidade + tempoCaminhadaTroca),
                    Arredondar(caminhadaTrocaMetros),
                    mesmaParada
                        ? [[paradaTrocaA.Latitude, paradaTrocaA.Longitude]]
                        : trechoTroca is { Geometria.Length: >= 2 }
                            ? trechoTroca.Geometria
                            : [[paradaTrocaA.Latitude,
                                paradaTrocaA.Longitude],
                               [paradaTrocaB.Latitude,
                                paradaTrocaB.Longitude]]));
            }
            etapas.Add(EtapaEspera(pernasCandidatas[i].ParadaEmbarque, pernas[i].Modal));
            etapas.Add(EtapaViagem(pernas[i]));
        }
        etapas.Add(EtapaCaminhada(
            $"Caminhada de {pernasCandidatas[^1].ParadaDesembarque.Nome}{ViaAcesso(caminhada?.Fim)} até {destino.Nome} ({RotuloCaminhada(caminhada?.Fim)}).",
            pernasCandidatas[^1].ParadaDesembarque, destinoParada,
            pernasCandidatas[^1].ParadaDesembarque.DistanciaMetros,
            caminhada?.Fim));

        // Totais a pe somam trecho a trecho: real onde o OSRM
        // respondeu, reta com fator onde nao respondeu.
        var trechosCaminhada = new[] { caminhada?.Inicio }
            .Concat(distanciasTrocaMetros.Select((_, i) =>
                // Troca na mesma estacao de BRT fica fora do
                // total a pe mesmo se um trecho real vier junto.
                i + 1 < pernasCandidatas.Count && MesmaEstacaoBrt(
                    pernasCandidatas[i], pernasCandidatas[i + 1])
                    ? null
                    : caminhada is not null && i < caminhada.Trocas.Count
                        ? caminhada.Trocas[i] : null))
            .Append(caminhada?.Fim).ToArray();
        var retasCaminhada = new[]
            {
                pernasCandidatas[0].ParadaEmbarque.DistanciaMetros
            }
            .Concat(distanciasTrocaMetros)
            .Append(pernasCandidatas[^1].ParadaDesembarque.DistanciaMetros)
            .ToArray();
        var caminhadaDistanciaTotal = trechosCaminhada
            .Select((trecho, i) => trecho?.DistanciaMetros
                ?? retasCaminhada[i] * FatorCaminhadaLinhaReta).Sum();
        var caminhadaTempoTotal = trechosCaminhada
            .Select((trecho, i) => trecho?.TempoMinutos
                ?? TempoCaminhada(retasCaminhada[i])).Sum();
        // Bolinhas de todas as pernas, sem duplicar a parada da
        // troca quando desce e embarca no mesmo ponto.
        var paradas = new List<ParadaRotaResposta>();
        foreach (var daPerna in paradasPorPerna)
            for (var i = 0; i < daPerna.Count; i++)
            {
                if (i == 0 && paradas.Count > 0
                    && paradas[^1].ParadaId == daPerna[i].ParadaId)
                    continue;
                paradas.Add(daPerna[i]);
            }
        return new RotaDiretaResposta(
            string.Join(" + ", pernas.Select(x => x.LinhaCodigo)),
            string.Join(" + ", pernas.Select(x => x.LinhaNome)),
            string.Join(" + ", pernas.Select(x => x.SentidoNome)),
            pernas[0].Modal,
            Arredondar(tempoTotalMinutos),
            Arredondar(caminhadaTempoTotal),
            Arredondar(pernas.Sum(x => EsperaModal(x.Modal))),
            Arredondar(pernas.Sum(x => x.TempoViagemMinutos)),
            Arredondar(caminhadaDistanciaTotal),
            tarifas.All(x => x is not null) ? tarifas.Sum(x => x!.Value) : null,
            pernas[0].Embarque, pernas[^1].Desembarque,
            etapas,
            etapas.SelectMany(x => x.Geometria).ToArray(),
            paradas,
            pernas.Length == 1 ? "direta" : "baldeacao",
            pernas, trocas.FirstOrDefault())
        {
            Trocas = trocas,
            NumeroBaldeacoes = trocas.Count,
            LinhasPreferidasAtendidas = linhasPreferidasAtendidas ?? [],
            LinhaNomeExibicao = string.Join(" + ",
                pernas.Select(x => x.LinhaNomeExibicao))
        };
    }

    // Recorta a geometria do padrao entre as fracoes de posicao do
    // embarque e do desembarque. Fracao invalida ou geometria curta
    // devolve null e quem chama usa as paradas como geometria.
    internal static double[][]? RecortarGeometria(
        IReadOnlyList<(double Latitude, double Longitude)> coordenadas,
        double fracaoInicio, double fracaoFim,
        double toleranciaMetros = 12)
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
        // Douglas-Peucker (12 m na viagem, mais no trecho antes do
        // embarque): corta o payload sem mudar o desenho visivel
        // no mapa (a rota vinha com 200+ KB de geometria).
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
            if (indice < 0 || maior <= toleranciaMetros) return;
            manter[indice] = true;
            Simplificar(ini, indice); Simplificar(indice, fim);
        }
        Simplificar(0, pontos.Count - 1);
        return pontos.Where((_, i) => manter[i]).ToArray();
    }

    // Trecho do padrao imediatamente antes do embarque, terminando
    // nele: de onde o veiculo vem. Teto em metros de tracado
    // antes do embarque, nao a linha inteira. Embarque no inicio
    // do padrao (ou a menos de 50 m dele) devolve vazio, que e a
    // verdade: nao ha veiculo vindo de antes. Fracao invalida ou
    // geometria curta tambem devolve vazio, sem inventar reta.
    internal static double[][] RecortarAntesEmbarque(
        IReadOnlyList<(double Latitude, double Longitude)> coordenadas,
        double fracaoEmbarque,
        double tetoMetros = TrechoAntesEmbarqueMetros)
    {
        if (coordenadas.Count < 2 || fracaoEmbarque <= 0
            || fracaoEmbarque > 1 || tetoMetros <= 0) return [];
        var total = 0.0;
        for (var i = 1; i < coordenadas.Count; i++)
            total += DistanciaMetros(
                coordenadas[i - 1].Latitude, coordenadas[i - 1].Longitude,
                coordenadas[i].Latitude, coordenadas[i].Longitude);
        var embarqueMetros = fracaoEmbarque * total;
        if (total <= 0 || embarqueMetros < 50) return [];
        var fracaoInicio = Math.Max(0,
            (embarqueMetros - tetoMetros) / total);
        return RecortarGeometria(coordenadas, fracaoInicio,
            fracaoEmbarque, ToleranciaAntesEmbarqueMetros) ?? [];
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
SELECT p.""Id"" AS ""ParadaId"", p.""ParadaPaiId"" AS ""ParadaPaiId"",
    p.""Nome"" AS ""Nome"",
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

    // Paradas dos trechos escolhidos (representantes e
    // alternativas), na ordem: bolinhas da viagem no mapa e
    // contagem honesta de quantas paradas ela passa, mais as
    // paradas do trecho antes do embarque (paradasAntesEmbarque).
    // Uma leitura so para todos os trechos, recorte por ordem em
    // memoria com o teto de 300 paradas por trecho da viagem.
    private async Task<Dictionary<Trecho,
        (IReadOnlyList<ParadaRotaResposta> Paradas,
         IReadOnlyList<ParadaRotaResposta> ParadasAntes)>>
        ParadasDosTrechosAsync(
            IReadOnlyList<Trecho> trechos, CancellationToken ct)
    {
        var resultado = new Dictionary<Trecho,
            (IReadOnlyList<ParadaRotaResposta>,
             IReadOnlyList<ParadaRotaResposta>)>();
        if (trechos.Count == 0) return resultado;
        var ids = trechos.Select(x => x.PadraoVersaoId).Distinct().ToArray();
        var ocorrencias = await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => ids.Contains(x.PadraoVersaoId))
            .OrderBy(x => x.PadraoVersaoId).ThenBy(x => x.Ordem)
            .Select(x => new
            {
                x.PadraoVersaoId, x.Ordem, x.DistanciaAcumuladaMetros,
                Parada = new ParadaRotaResposta(
                    x.ParadaId, x.Parada.Nome,
                    x.Parada.Localizacao.Y, x.Parada.Localizacao.X, x.Ordem)
            })
            .ToListAsync(ct);
        var porPadrao = ocorrencias.GroupBy(x => x.PadraoVersaoId)
            .ToDictionary(g => g.Key, g => g.ToArray());
        foreach (var trecho in trechos)
        {
            if (!porPadrao.TryGetValue(trecho.PadraoVersaoId, out var doPadrao))
            {
                resultado[trecho] = ([], []);
                continue;
            }
            resultado[trecho] = (
                doPadrao
                    .Where(x => x.Ordem >= trecho.OrdemInicio
                        && x.Ordem <= trecho.OrdemFim)
                    .Take(300).Select(x => x.Parada).ToArray(),
                ParadasAntesEmbarqueDe(
                    doPadrao.Select(x => (x.Ordem,
                        x.DistanciaAcumuladaMetros, x.Parada)).ToArray(),
                    trecho.OrdemInicio));
        }
        return resultado;
    }

    // Paradas do trecho antes do embarque: anteriores na ordem do
    // sentido, sem a do embarque, dentro dos 12 km anteriores
    // pela distancia acumulada do padrao e no maximo as ultimas
    // 40. Sem distancia acumulada confiavel no embarque, ficam
    // as ultimas 40 anteriores, igual ao fallback da geometria.
    // Embarque na primeira parada: vazio, sem inventar parada.
    internal static IReadOnlyList<ParadaRotaResposta>
        ParadasAntesEmbarqueDe(
            IReadOnlyList<(int Ordem, double DistanciaAcumuladaMetros,
                ParadaRotaResposta Parada)> ocorrencias,
            int ordemEmbarque)
    {
        var embarque = ocorrencias
            .FirstOrDefault(x => x.Ordem == ordemEmbarque);
        if (embarque.Parada is null) return [];
        var anteriores = ocorrencias
            .Where(x => x.Ordem < ordemEmbarque)
            .OrderBy(x => x.Ordem).ToArray();
        if (embarque.DistanciaAcumuladaMetros > 0)
            anteriores = anteriores.Where(x =>
                x.DistanciaAcumuladaMetros
                    >= embarque.DistanciaAcumuladaMetros
                        - TrechoAntesEmbarqueMetros
                && x.DistanciaAcumuladaMetros
                    <= embarque.DistanciaAcumuladaMetros).ToArray();
        return anteriores
            .TakeLast(LimiteParadasAntesEmbarque)
            .Select(x => x.Parada).ToArray();
    }

    // Geometria da viagem e trecho antes do embarque de cada
    // trecho, recortados da geometria do padrao (em cache). Sem
    // recorte confiavel, os dois saem da sequencia de paradas:
    // viagem entre embarque e desembarque, antes das paradas
    // anteriores ao embarque terminando nele.
    private async Task<Dictionary<Trecho,
        (double[][] Geometria, double[][] AntesEmbarque)>> GeometriasAsync(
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
        var resultado = new Dictionary<Trecho,
            (double[][] Geometria, double[][] AntesEmbarque)>();
        var semRecorte = new List<Trecho>();
        foreach (var trecho in trechos)
        {
            var recorte = coordenadas.TryGetValue(trecho.PadraoVersaoId, out var pontos)
                ? RecortarGeometria(pontos, trecho.PosicaoInicio, trecho.PosicaoFim)
                : null;
            if (recorte is null)
            {
                semRecorte.Add(trecho);
                continue;
            }
            resultado[trecho] = (recorte,
                RecortarAntesEmbarque(pontos!, trecho.PosicaoInicio));
        }
        if (semRecorte.Count == 0) return resultado;
        // Uma leitura so para todos os trechos sem recorte, em vez
        // de uma consulta por trecho.
        var idsSemRecorte = semRecorte.Select(x => x.PadraoVersaoId)
            .Distinct().ToArray();
        var ocorrencias = await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => idsSemRecorte.Contains(x.PadraoVersaoId))
            .OrderBy(x => x.PadraoVersaoId).ThenBy(x => x.Ordem)
            .Select(x => new
            {
                x.PadraoVersaoId, x.Ordem, x.DistanciaAcumuladaMetros,
                Latitude = x.Parada.Localizacao.Y,
                Longitude = x.Parada.Localizacao.X
            })
            .ToListAsync(ct);
        var porPadrao = ocorrencias.GroupBy(x => x.PadraoVersaoId)
            .ToDictionary(g => g.Key, g => g.ToArray());
        foreach (var trecho in semRecorte)
        {
            if (!porPadrao.TryGetValue(trecho.PadraoVersaoId, out var doPadrao))
                continue;
            var viagem = doPadrao
                .Where(x => x.Ordem >= trecho.OrdemInicio
                    && x.Ordem <= trecho.OrdemFim)
                .Select(x => new[] { x.Latitude, x.Longitude }).ToArray();
            if (viagem.Length < 2) continue;
            resultado[trecho] = (viagem, AntesPorParadas(
                doPadrao.Select(x => (x.Ordem,
                    x.DistanciaAcumuladaMetros, x.Latitude,
                    x.Longitude)).ToArray(),
                trecho.OrdemInicio));
        }
        return resultado;
    }

    // Antes do embarque pela sequencia de paradas, quando nao ha
    // geometria do padrao: paradas anteriores dentro do teto de
    // distancia acumulada (ultimas 40 no maximo), na ordem,
    // terminando na parada do embarque para conectar com a
    // viagem. Sem parada anterior, vazio.
    internal static double[][] AntesPorParadas(
        IReadOnlyList<(int Ordem, double DistanciaAcumuladaMetros,
            double Latitude, double Longitude)> ocorrencias,
        int ordemEmbarque)
    {
        var embarque = ocorrencias
            .FirstOrDefault(x => x.Ordem == ordemEmbarque);
        if (embarque.Ordem != ordemEmbarque) return [];
        var anteriores = ocorrencias
            .Where(x => x.Ordem < ordemEmbarque)
            .OrderBy(x => x.Ordem).ToArray();
        if (embarque.DistanciaAcumuladaMetros > 0)
            anteriores = anteriores.Where(x =>
                x.DistanciaAcumuladaMetros
                    >= embarque.DistanciaAcumuladaMetros
                        - TrechoAntesEmbarqueMetros
                && x.DistanciaAcumuladaMetros
                    <= embarque.DistanciaAcumuladaMetros).ToArray();
        var pontos = anteriores
            .TakeLast(LimiteParadasAntesEmbarque)
            .Select(x => new[] { x.Latitude, x.Longitude }).ToList();
        if (pontos.Count == 0) return [];
        pontos.Add([embarque.Latitude, embarque.Longitude]);
        return pontos.ToArray();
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
        return (AplicarEntradaCurada(
                ValidarLugar(pedido.Origem, "origem")),
            AplicarEntradaCurada(
                ValidarLugar(pedido.Destino, "destino")), raio,
            ValidarOpcoes(pedido));
    }

    internal static OpcoesRotas ValidarOpcoes(RotaDiretaRequest pedido)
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
        var preferidas = ParseLinhas(pedido.LinhasPreferidas,
            "linhasPreferidas", 6);
        var forcadas = ParseLinhas(pedido.LinhasForcadas,
            "linhasForcadas", MaximoLinhasForcadas);
        var maximoBaldeacoes = pedido.MaximoBaldeacoes ?? MaximoBaldeacoesTeto;
        // Acima do teto comum so a cadeia forcada completa: as
        // forcadas cobrem todas as pernas, entao a busca continua
        // dirigida e barata. Sem isso, teto continua sendo o da
        // busca comum, para nao abrir combinatoria de 3+ trocas.
        var cadeiaCompleta = forcadas.Count >= MaximoBaldeacoesTeto + 2
            && forcadas.Count == maximoBaldeacoes + 1;
        if (maximoBaldeacoes < 0
            || maximoBaldeacoes > MaximoBaldeacoesCadeiaForcada
            || (maximoBaldeacoes > MaximoBaldeacoesTeto
                && !cadeiaCompleta))
            throw new ArgumentException(
                $"maximoBaldeacoes deve ser de 0 a {MaximoBaldeacoesTeto}, "
                + $"ou de {MaximoBaldeacoesTeto + 1} a "
                + $"{MaximoBaldeacoesCadeiaForcada} somente quando "
                + "linhasForcadas cobre todas as pernas "
                + "(quantidade de linhas forçadas igual a "
                + "maximoBaldeacoes + 1, de 4 a 6 linhas).");
        if (forcadas.Count > maximoBaldeacoes + 1)
            throw new ArgumentException(
                "linhasForcadas pede mais linhas do que o número de pernas "
                + $"com maximoBaldeacoes {maximoBaldeacoes}; aumente "
                + "maximoBaldeacoes ou reduza as linhas forçadas.");
        if (modais is not null)
        {
            var foraDoFiltro = forcadas
                .Where(x => x.Modal is not null && !modais.Contains(x.Modal))
                .Select(x => x.Original).ToArray();
            if (foraDoFiltro.Length > 0)
                throw new ArgumentException(
                    "linhasForcadas fora de modaisPermitidos: "
                    + string.Join(", ", foraDoFiltro) + ".");
        }
        return new(modais, ordenacao, limite, maximoBaldeacoes,
            preferidas, forcadas);
    }

    // "brt:10", "metro:1", "884": prefixo de modal opcional com
    // dois-pontos, codigo alfanumerico. Preferida repetida conta
    // uma vez; forcada repetida mantem a ordem pedida.
    internal static IReadOnlyList<LinhaEspecificada> ParseLinhas(
        string[]? linhas, string campo, int maximo)
    {
        if (linhas is null) return [];
        var resultado = new List<LinhaEspecificada>();
        foreach (var texto in linhas)
        {
            var original = (texto ?? "").Trim();
            if (original.Length == 0) continue;
            var partes = original.Split(':', 2);
            string? modal = null;
            var codigoTexto = original;
            if (partes.Length == 2)
            {
                modal = ModalPedido(partes[0]);
                if (modal is null)
                    throw new ArgumentException(
                        $"{campo} inválido: {original}. Use codigo ou "
                        + "modal:codigo com modal em: "
                        + string.Join(", ", ModaisConhecidos) + ".");
                codigoTexto = partes[1];
            }
            var codigo = NormalizarCodigoLinha(codigoTexto);
            if (codigo.Length is 0 or > 12)
                throw new ArgumentException(
                    $"{campo} inválido: {original}. Informe o codigo da "
                    + "linha, ex.: \"884\" ou \"brt:22\".");
            var linha = new LinhaEspecificada(modal, codigo, original);
            if (campo == "linhasPreferidas"
                && resultado.Any(x => x.Modal == linha.Modal
                    && x.Codigo == linha.Codigo)) continue;
            resultado.Add(linha);
        }
        if (resultado.Count > maximo)
            throw new ArgumentException(
                $"{campo} aceita no máximo {maximo} linhas.");
        return resultado;
    }

    private static string? ModalPedido(string texto)
    {
        var chave = texto.Trim().ToLowerInvariant()
            .Replace("ô", "o").Replace("ó", "o").Replace("ã", "a");
        return chave switch
        {
            "onibus" or "bus" => "onibus",
            "brt" => "brt",
            "vlt" => "vlt",
            "metro" => "metro",
            "trem" => "trem",
            "barca" or "barcas" => "barca",
            _ => null
        };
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

// Extensao dos pools de rotas (metodo de extensao precisa de
// classe estatica; o servico e parcial com estado).
internal static class RotasPoolExtensions
{
    // Corta o pool ja ordenado pelo criterio sem deixar uma
    // estrutura equivalente encher as vagas e expulsar estruturas
    // diferentes antes da selecao; as equivalentes que ficam
    // (ate o teto por estrutura) viram alternativas depois.
    internal static IEnumerable<T> LimitarPoolEquivalentes<T>(
        this IEnumerable<T> ordenado, int limite,
        Func<T, string> chaveEstrutura)
    {
        var porEstrutura = new Dictionary<string, int>();
        var total = 0;
        foreach (var item in ordenado)
        {
            if (total >= limite) yield break;
            var chave = chaveEstrutura(item);
            porEstrutura.TryGetValue(chave, out var quantas);
            if (quantas >= RotaDiretaService.LimiteEquivalentesPorEstruturaPool) continue;
            porEstrutura[chave] = quantas + 1;
            total++;
            yield return item;
        }
    }
}
