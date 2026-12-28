using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace NoPonto.Application.GPS;

// ITS direcionada em sombra (onibus): quando um veiculo some do GTFS-RT ou
// volta sem sentido por mais de 60s, sorteia episodios por estrato e consulta
// a ITS por id_veiculo (o id do GTFS e o mesmo da ITS, sonda de 2026-12-24),
// no minuto anterior (m-1, com fallback m-2 se vazio). So mede: nada aqui
// publica posicao nem alimenta ETA, Radar, frequencia, historico ou snapshot.
// Veiculo achado so na ITS e nao confirmado (fantasma potencial), nunca
// sucesso: a ponte so e julgada quando o GTFS volta, comparando linha,
// sentido e progresso do retorno. Desligada por padrao; com a flag desligada
// o ciclo operacional nao muda e nenhuma consulta e feita.
public sealed class ItsDirecionadaShadowOptions
{
    public bool Enabled { get; set; }
    // Teto duro de consultas HTTP por minuto, incluindo controle e m-2.
    public int MaxConsultasPorMinuto { get; set; } = 6;
    // Percentual de episodios consultados que ganham um controle pareado
    // (veiculo saudavel, mesma linha quando possivel) na mesma rodada.
    public int ControlePercentual { get; set; } = 15;
    public int EpisodioMinimoSegundos { get; set; } = 60;
    // GPS da ITS so e util com ate esta idade na hora da consulta.
    public int GpsUtilMaxSegundos { get; set; } = 90;
    public int MaxVeiculos { get; set; } = 5000;
    public int ExpiracaoEpisodioMinutos { get; set; } = 30;
    public int PonteExpiracaoMinutos { get; set; } = 15;
    public int IntervaloMinimoEntreConsultasMs { get; set; } = 1000;
    public int TimeoutConsultaSegundos { get; set; } = 10;
    public bool ConfiguracaoInvalida { get; set; }

    public bool Valid() =>
        MaxConsultasPorMinuto is >= 1 and <= 6
        && ControlePercentual is >= 0 and <= 50
        && EpisodioMinimoSegundos is >= 30 and <= 600
        && GpsUtilMaxSegundos is >= 15 and <= 90
        && MaxVeiculos is >= 100 and <= 50000
        && ExpiracaoEpisodioMinutos is >= 5 and <= 240
        && PonteExpiracaoMinutos is >= 5 and <= 60
        && IntervaloMinimoEntreConsultasMs is >= 0 and <= 10000
        && TimeoutConsultaSegundos is >= 1 and <= 30;
}

public sealed record ItsDirecionadaResposta(
    IReadOnlyList<GpsDatarioVehicleDto> Registros,
    IReadOnlyDictionary<string, string> ProvidersStatus);

public interface IItsDirecionadaClient
{
    Task<ItsDirecionadaResposta> ConsultarAsync(
        string idVeiculo, DateTimeOffset minutoUtc, CancellationToken ct);
}

// Consulta direcionada barata (~2,6 KB na sonda): um veiculo, um minuto.
// Reusa o cliente limitado da ITS operacional, sem tocar a aquisicao dela.
public sealed class ItsDirecionadaClient(GpsDatarioClient client) : IItsDirecionadaClient
{
    public async Task<ItsDirecionadaResposta> ConsultarAsync(
        string idVeiculo, DateTimeOffset minutoUtc, CancellationToken ct)
    {
        var page = await client.BuscarPaginaLimitadaAsync(
            new GpsDatarioQuery(MinutoUtc: minutoUtc, Sistema: "sppo", Modo: "onibus",
                IdVeiculo: idVeiculo, Limit: 100),
            null, 256 * 1024, ct);
        return new ItsDirecionadaResposta(
            page.Data ?? [],
            page.ProvidersStatus ?? new Dictionary<string, string>());
    }
}

public sealed record ItsDirecionadaEstratoEstado(
    string Tipo, string Faixa, long Elegiveis, long Consultados);

public sealed record ItsDirecionadaShadowEstado(
    bool Ativo, bool Habilitado, bool ConfiguracaoValida, bool PausadoFallback,
    long CiclosObservados, long CiclosPausadosFallback, int VeiculosAcompanhados,
    int EpisodiosAbertosSumiu, int EpisodiosAbertosSemSentido,
    int EpisodiosElegiveis, int PontesPendentes, long DescartesOverflow,
    long ConsultasHttp, long ConsultasEpisodio, long ConsultasControle,
    long ConsultasMinutoAnterior, long ConsultasFallbackMinuto2,
    int ConsultasUltimoMinuto, long RodadasSemOrcamento,
    long NaoAchadoEpisodio, long NaoAchadoControle,
    long ProviderIncompleto, long ProviderPending,
    long FalhasHttp, long FalhasTimeout, long Falhas429,
    long RegistrosBrutos, long RegistrosAposDedupe, long DuplicadosDescartados,
    long RegistrosOutroVeiculo, long RegistrosInvalidos,
    long PosicaoFornecedorZirix, long PosicaoFornecedorConecta,
    long PosicaoFornecedorOutro,
    long SentidoZirixPresente, long SentidoZirixAusente,
    long RouteConectaPresente, long TripConectaIgnorado,
    long ServicoSn884Mapeado, long ServicoDivergente,
    long GpsUtil, long GpsVelho, long GpsFuturo, long GpsIncoerente,
    long AchadoNaoConfirmado, long AchadoInutil,
    long PonteCorreta, long PonteErrada, long PonteErradaLinha,
    long PonteErradaSentido, long PonteErradaProgresso,
    long PonteErradaDistancia, long PonteSemRetorno,
    long ControleIdAchado, long ControleGpsUtil,
    long ControleDistanciaAte100m, long ControleDistancia101a300m,
    long ControleDistancia301a1000m, long ControleDistanciaAcima1000m,
    double ControleDistanciaSomaMetros,
    long ControleAtrasoAte30s, long ControleAtraso31a90s,
    long ControleAtrasoAcima90s, double ControleAtrasoSomaSegundos,
    long ControleSentidoConfere, long ControleSentidoDivergue,
    long ControleSentidoAusente,
    DateTimeOffset? UltimaConsultaEm, DateTimeOffset? UltimoCicloEm,
    IReadOnlyList<ItsDirecionadaEstratoEstado> Estratos,
    IReadOnlyDictionary<string, long> ProvidersStatus,
    // Subgrupo seguro da ponte (ItsPonteFiltroSeguro), aditivo.
    ItsPonteSeguraEstado? PonteSegura = null,
    // Estratos de julgamento da ponte geral e segura, aditivo.
    IReadOnlyList<ItsPonteEstratoEstado>? PonteEstratos = null,
    // Regra congelada da ponte (ItsPonteRegraCongelada), aditivo.
    ItsPonteCongeladaEstado? PonteCongelada = null);

public sealed class ItsDirecionadaShadowService(
    ItsDirecionadaShadowOptions options,
    IItsDirecionadaClient client,
    Func<double>? sorteio = null,
    Func<TimeSpan, CancellationToken, Task>? atraso = null)
{
    private sealed class Ponte
    {
        public required string LinhaEsperada;
        public string? SentidoIts;
        public Guid? SentidoAnteriorId;
        public string? DirectionAnterior;
        public double? ProgressoAnterior;
        public double LatitudeIts;
        public double LongitudeIts;
        public DateTimeOffset GpsItsEm;
        public DateTimeOffset ConsultadaEm;
        public bool Segura;
        public bool Congelada;
        public required ItsPonteFaixas Faixas;
    }

    private sealed class Veiculo
    {
        public string Linha = "";
        public Guid? SentidoId;
        public string? DirectionTexto;
        public double? Progresso;
        public double Latitude;
        public double Longitude;
        public DateTimeOffset TimestampGps;
        public DateTimeOffset UltimaPresencaEm;
        public bool Presente;
        public DateTimeOffset? EpisodioDesde;
        public bool EpisodioSumiu;
        public bool ElegivelContado;
        public int Tentativas;
        public DateTimeOffset? UltimaTentativaEm;
        public bool ConsultaFinalizada;
        public bool EmConsulta;
        public Ponte? PontePendente;
        public DateTimeOffset? UltimoControleEm;
    }

    private sealed record Candidato(
        string Ordem, string Linha, Guid? SentidoId, string? DirectionTexto,
        double? Progresso, double Latitude, double Longitude,
        DateTimeOffset TimestampGps, string Tipo, string Faixa,
        DateTimeOffset? EpisodioDesde);

    private sealed record Achado(
        bool Util, double Latitude, double Longitude, DateTimeOffset GpsEm,
        string? SentidoZirix, string? ServicoMapeado,
        string? FornecedorPosicao = null, DateTimeOffset? SentidoGpsEm = null);

    private readonly object _gate = new();
    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly Dictionary<string, Veiculo> _veiculos =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly List<DateTimeOffset> _consultas = [];
    private readonly Dictionary<string, long> _providersStatus =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (long Elegiveis, long Consultados)> _estratos =
        new(StringComparer.Ordinal);
    private readonly Func<double> _sorteio = sorteio ?? (() => Random.Shared.NextDouble());
    private readonly Func<TimeSpan, CancellationToken, Task> _atraso =
        atraso ?? ((espera, ct) => Task.Delay(espera, ct));
    private bool _pausadoFallback;
    private DateTimeOffset? _pausadoAte;
    private DateTimeOffset? _ultimaConsultaEm;
    private DateTimeOffset? _ultimoCicloEm;
    private long _ciclos, _ciclosPausados, _overflow, _consultasHttp;
    private long _consultasEpisodio, _consultasControle, _consultasM1, _consultasM2;
    private long _rodadasSemOrcamento, _naoAchadoEpisodio, _naoAchadoControle;
    private long _providerIncompleto, _providerPending;
    private long _falhasHttp, _falhasTimeout, _falhas429;
    private long _registrosBrutos, _registrosDedupe, _duplicados;
    private long _outroVeiculo, _invalidos;
    private long _posZirix, _posConecta, _posOutro;
    private long _sentidoPresente, _sentidoAusente, _routeConecta, _tripIgnorado;
    private long _sn884, _servicoDivergente;
    private long _gpsUtil, _gpsVelho, _gpsFuturo, _gpsIncoerente;
    private long _achadoNaoConfirmado, _achadoInutil;
    private long _ponteCorreta, _ponteErrada, _ponteErradaLinha;
    private long _ponteErradaSentido, _ponteErradaProgresso;
    private long _ponteErradaDistancia, _ponteSemRetorno;
    private long _controleAchado, _controleUtil;
    private long _dist100, _dist300, _dist1000, _distMais;
    private double _distSoma;
    private long _atraso30, _atraso90, _atrasoMais;
    private double _atrasoSoma;
    private long _sentidoConfere, _sentidoDivergue, _sentidoControleAusente;
    private long _seguraAvaliadas, _seguras;
    private long _seguraRecusadaLinha, _seguraRecusadaSentido;
    private long _seguraRecusadaProgresso, _seguraRecusadaGps;
    private long _seguraCorreta, _seguraErrada, _seguraErradaLinha;
    private long _seguraErradaSentido, _seguraErradaProgresso;
    private long _seguraErradaDistancia, _seguraSemRetorno;
    private long _congeladaAvaliadas, _congeladas;
    private long _congeladaRecusadaAusencia, _congeladaRecusadaLinha;
    private long _congeladaRecusadaSentido, _congeladaRecusadaProgresso;
    private long _congeladaRecusadaGps;
    private long _congeladaCorreta, _congeladaErrada, _congeladaErradaLinha;
    private long _congeladaErradaSentido, _congeladaErradaProgresso;
    private long _congeladaErradaDistancia, _congeladaSemRetorno;
    private readonly ItsPonteEstratosContadores _ponteEstratos = new();

    public bool Ativo => options.Enabled && options.Valid()
        && !options.ConfiguracaoInvalida;
    public ItsDirecionadaShadowOptions Options => options;

    // Um ciclo ja enriquecido do polling. So le as posicoes: nao altera a
    // lista, nao publica nada e nao dispara rede (a rodada e do worker).
    public void ObservarCiclo(IReadOnlyList<PosicaoVeiculoDto> posicoes,
        DateTimeOffset agora)
    {
        if (!Ativo) return;
        lock (_gate)
        {
            _ciclos++;
            _ultimoCicloEm = agora;
            var onibus = posicoes.Where(EhOnibus).ToList();
            // Fallback ITS servindo o operacional (ou hibrido): a fonte ja e
            // a ITS, consultar direcionado so duplicaria carga e medicao.
            var viaIts = onibus.Count(p => string.Equals(
                p.ObservacaoEstrutural?.Source, GpsSourceNames.ItsCurrent,
                StringComparison.OrdinalIgnoreCase));
            if (onibus.Count > 0)
                _pausadoFallback = viaIts * 2 >= onibus.Count;
            if (_pausadoFallback)
            {
                _ciclosPausados++;
                Expirar(agora);
                return;
            }
            var presentes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var posicao in onibus)
            {
                if (string.IsNullOrWhiteSpace(posicao.Ordem)) continue;
                if (!presentes.Add(posicao.Ordem)) continue;
                Observar(posicao, agora);
            }
            foreach (var (ordem, veiculo) in _veiculos)
            {
                if (presentes.Contains(ordem) || !veiculo.Presente) continue;
                veiculo.Presente = false;
                if (veiculo.EpisodioDesde is null)
                {
                    veiculo.EpisodioDesde = agora;
                    veiculo.EpisodioSumiu = true;
                }
                else veiculo.EpisodioSumiu = true;
            }
            ContarElegiveis(agora);
            Expirar(agora);
        }
    }

    private void Observar(PosicaoVeiculoDto posicao, DateTimeOffset agora)
    {
        if (!_veiculos.TryGetValue(posicao.Ordem, out var veiculo))
        {
            if (_veiculos.Count >= options.MaxVeiculos)
            {
                _overflow++;
                return;
            }
            veiculo = new Veiculo();
            _veiculos[posicao.Ordem] = veiculo;
        }
        var comSentido = posicao.SentidoId is { } s && s != Guid.Empty;
        if (comSentido && veiculo.PontePendente is { } ponte)
            JulgarPonte(veiculo, ponte, posicao, agora);
        if (!string.IsNullOrWhiteSpace(posicao.CodigoLinha))
            veiculo.Linha = posicao.CodigoLinha.Trim();
        if (comSentido)
        {
            veiculo.SentidoId = posicao.SentidoId;
            veiculo.EpisodioDesde = null;
            veiculo.ElegivelContado = false;
            veiculo.Tentativas = 0;
            veiculo.ConsultaFinalizada = false;
        }
        else if (veiculo.EpisodioDesde is null)
        {
            veiculo.EpisodioDesde = agora;
            veiculo.EpisodioSumiu = false;
        }
        else veiculo.EpisodioSumiu = false;
        var direction = DirectionTexto(posicao.ObservacaoEstrutural?.DirectionId);
        if (direction is not null) veiculo.DirectionTexto = direction;
        if (posicao.PosicaoNaRota is { } progresso) veiculo.Progresso = progresso;
        veiculo.Latitude = posicao.Latitude;
        veiculo.Longitude = posicao.Longitude;
        veiculo.TimestampGps = posicao.TimestampGps;
        veiculo.UltimaPresencaEm = agora;
        veiculo.Presente = true;
    }

    private void JulgarPonte(Veiculo veiculo, Ponte ponte,
        PosicaoVeiculoDto retorno, DateTimeOffset agora)
    {
        veiculo.PontePendente = null;
        if (agora - ponte.ConsultadaEm
            > TimeSpan.FromMinutes(options.PonteExpiracaoMinutos))
        {
            _ponteSemRetorno++;
            if (ponte.Segura) _seguraSemRetorno++;
            if (ponte.Congelada) _congeladaSemRetorno++;
            _ponteEstratos.RegistrarDesfecho(ponte.Faixas, ponte.Segura,
                null, false, false, false, false, false);
            return;
        }
        var erradaLinha = !string.Equals(retorno.CodigoLinha?.Trim(),
            ponte.LinhaEsperada, StringComparison.OrdinalIgnoreCase);
        var directionRetorno = DirectionTexto(
            retorno.ObservacaoEstrutural?.DirectionId);
        var erradaSentido = false;
        if (ponte.SentidoIts is not null && directionRetorno is not null
            && ponte.SentidoIts != directionRetorno)
            erradaSentido = true;
        else if (ponte.SentidoIts is not null && ponte.DirectionAnterior is not null
            && ponte.SentidoAnteriorId is { } anterior
            && retorno.SentidoId is { } retornoSentido)
        {
            var esperadoMesmo = ponte.SentidoIts == ponte.DirectionAnterior;
            var retornoMesmo = retornoSentido == anterior;
            erradaSentido = esperadoMesmo != retornoMesmo;
        }
        var mesmoSentido = ponte.SentidoAnteriorId is { } ant
            && retorno.SentidoId == ant;
        var erradaProgresso = mesmoSentido
            && ponte.ProgressoAnterior is { } antes
            && retorno.PosicaoNaRota is { } depois && depois < antes - 0.10;
        var distancia = DistanciaMetros(ponte.LatitudeIts, ponte.LongitudeIts,
            retorno.Latitude, retorno.Longitude);
        var limite = 1000 + Math.Max(0, (agora - ponte.GpsItsEm).TotalSeconds) * 30;
        var erradaDistancia = distancia > limite;
        if (erradaLinha) _ponteErradaLinha++;
        if (erradaSentido) _ponteErradaSentido++;
        if (erradaProgresso) _ponteErradaProgresso++;
        if (erradaDistancia) _ponteErradaDistancia++;
        var errada = erradaLinha || erradaSentido || erradaProgresso
            || erradaDistancia;
        if (errada) _ponteErrada++;
        else _ponteCorreta++;
        _ponteEstratos.RegistrarDesfecho(ponte.Faixas, ponte.Segura,
            Math.Max(0, (agora - ponte.ConsultadaEm).TotalSeconds),
            errada, erradaLinha, erradaSentido, erradaProgresso,
            erradaDistancia);
        if (ponte.Segura)
        {
            if (erradaLinha) _seguraErradaLinha++;
            if (erradaSentido) _seguraErradaSentido++;
            if (erradaProgresso) _seguraErradaProgresso++;
            if (erradaDistancia) _seguraErradaDistancia++;
            if (errada) _seguraErrada++;
            else _seguraCorreta++;
        }
        if (!ponte.Congelada) return;
        if (erradaLinha) _congeladaErradaLinha++;
        if (erradaSentido) _congeladaErradaSentido++;
        if (erradaProgresso) _congeladaErradaProgresso++;
        if (erradaDistancia) _congeladaErradaDistancia++;
        if (errada) _congeladaErrada++;
        else _congeladaCorreta++;
    }

    private void ContarElegiveis(DateTimeOffset agora)
    {
        foreach (var veiculo in _veiculos.Values)
        {
            if (!Elegivel(veiculo, agora) || veiculo.ElegivelContado) continue;
            veiculo.ElegivelContado = true;
            var chave = ChaveEstrato(Tipo(veiculo), Faixa(veiculo, agora));
            var atual = _estratos.GetValueOrDefault(chave);
            _estratos[chave] = (atual.Elegiveis + 1, atual.Consultados);
        }
    }

    private bool Elegivel(Veiculo veiculo, DateTimeOffset agora) =>
        veiculo.EpisodioDesde is { } desde
        && agora - desde > TimeSpan.FromSeconds(options.EpisodioMinimoSegundos)
        && !string.IsNullOrWhiteSpace(veiculo.Linha)
        && veiculo.PontePendente is null
        && !veiculo.EmConsulta
        && !veiculo.ConsultaFinalizada
        && (veiculo.Tentativas == 0
            || (veiculo.Tentativas < 2 && veiculo.UltimaTentativaEm is { } ultima
                && agora - ultima > TimeSpan.FromSeconds(120)));

    private static string Tipo(Veiculo veiculo) =>
        veiculo.EpisodioSumiu ? "sumiu" : "sem_sentido";

    private string Faixa(Veiculo veiculo, DateTimeOffset agora)
    {
        var segundos = veiculo.EpisodioDesde is { } desde
            ? (agora - desde).TotalSeconds : 0;
        return segundos <= 120 ? "61-120" : segundos <= 300 ? "121-300" : ">300";
    }

    private static string ChaveEstrato(string tipo, string faixa) => $"{tipo}|{faixa}";

    private void Expirar(DateTimeOffset agora)
    {
        List<string>? remover = null;
        foreach (var (ordem, veiculo) in _veiculos)
        {
            if (veiculo.PontePendente is { } ponte
                && agora - ponte.ConsultadaEm
                    > TimeSpan.FromMinutes(options.PonteExpiracaoMinutos))
            {
                veiculo.PontePendente = null;
                _ponteSemRetorno++;
                if (ponte.Segura) _seguraSemRetorno++;
                if (ponte.Congelada) _congeladaSemRetorno++;
                _ponteEstratos.RegistrarDesfecho(ponte.Faixas, ponte.Segura,
                    null, false, false, false, false, false);
            }
            if (!veiculo.Presente
                && agora - veiculo.UltimaPresencaEm
                    > TimeSpan.FromMinutes(options.ExpiracaoEpisodioMinutos))
                (remover ??= []).Add(ordem);
        }
        if (remover is null) return;
        foreach (var ordem in remover) _veiculos.Remove(ordem);
    }

    // Rodada serializada do worker: sorteia episodios por estrato dentro do
    // teto de consultas por minuto e, em 15% deles, um controle pareado.
    public async Task<int> ExecutarRodadaAsync(DateTimeOffset agora,
        CancellationToken ct = default)
    {
        if (!Ativo) return 0;
        await _serial.WaitAsync(ct);
        try
        {
            List<Candidato> selecionados;
            lock (_gate)
            {
                if (_pausadoFallback || (_pausadoAte is { } ate && agora < ate))
                    return 0;
                Expirar(agora);
                ContarElegiveis(agora);
                var orcamento = Orcamento(agora);
                var elegiveis = _veiculos
                    .Where(x => Elegivel(x.Value, agora))
                    .Select(x => CandidatoDe(x.Key, x.Value, agora))
                    .ToList();
                if (orcamento <= 0)
                {
                    if (elegiveis.Count > 0) _rodadasSemOrcamento++;
                    return 0;
                }
                selecionados = SortearPorEstrato(elegiveis, orcamento);
                foreach (var candidato in selecionados)
                {
                    var veiculo = _veiculos[candidato.Ordem];
                    veiculo.EmConsulta = true;
                    veiculo.Tentativas++;
                    veiculo.UltimaTentativaEm = agora;
                    var chave = ChaveEstrato(candidato.Tipo, candidato.Faixa);
                    var atual = _estratos.GetValueOrDefault(chave);
                    _estratos[chave] = (atual.Elegiveis, atual.Consultados + 1);
                }
            }
            var feitas = 0;
            foreach (var candidato in selecionados)
            {
                if (Orcamento(agora) <= 0)
                {
                    lock (_gate) _veiculos[candidato.Ordem].EmConsulta = false;
                    continue;
                }
                await ConsultarEpisodioAsync(candidato, agora, ct);
                feitas++;
                if (_sorteio() * 100 < options.ControlePercentual
                    && Orcamento(agora) > 0)
                    await ConsultarControleAsync(candidato, agora, ct);
            }
            return feitas;
        }
        finally { _serial.Release(); }
    }

    private int Orcamento(DateTimeOffset agora)
    {
        lock (_gate)
        {
            _consultas.RemoveAll(x => agora - x > TimeSpan.FromSeconds(60));
            return options.MaxConsultasPorMinuto - _consultas.Count;
        }
    }

    private List<Candidato> SortearPorEstrato(List<Candidato> elegiveis, int teto)
    {
        var grupos = elegiveis
            .GroupBy(x => ChaveEstrato(x.Tipo, x.Faixa))
            .Select(g => Embaralhar(g.ToList()))
            .ToList();
        var resultado = new List<Candidato>();
        for (var rodada = 0; resultado.Count < teto; rodada++)
        {
            var avancou = false;
            foreach (var grupo in grupos)
            {
                if (rodada >= grupo.Count || resultado.Count >= teto) continue;
                resultado.Add(grupo[rodada]);
                avancou = true;
            }
            if (!avancou) break;
        }
        return resultado;
    }

    private List<Candidato> Embaralhar(List<Candidato> itens)
    {
        for (var i = itens.Count - 1; i > 0; i--)
        {
            var j = Math.Min(i, (int)(_sorteio() * (i + 1)));
            (itens[i], itens[j]) = (itens[j], itens[i]);
        }
        return itens;
    }

    private Candidato CandidatoDe(string ordem, Veiculo veiculo,
        DateTimeOffset agora) => new(
        ordem, veiculo.Linha, veiculo.SentidoId, veiculo.DirectionTexto,
        veiculo.Progresso, veiculo.Latitude, veiculo.Longitude,
        veiculo.TimestampGps, Tipo(veiculo), Faixa(veiculo, agora),
        veiculo.EpisodioDesde);

    private async Task ConsultarEpisodioAsync(Candidato candidato,
        DateTimeOffset agora, CancellationToken ct)
    {
        var (achado, finalizar) = await ConsultarAsync(candidato, agora, controle: false, ct);
        lock (_gate)
        {
            if (!_veiculos.TryGetValue(candidato.Ordem, out var veiculo)) return;
            veiculo.EmConsulta = false;
            if (finalizar) veiculo.ConsultaFinalizada = true;
            if (achado is null) return; // nao achado/incompleto/falha ja contados
            if (!achado.Util)
            {
                _achadoInutil++;
                return;
            }
            // So ITS nao confirma nada: fica pendente do retorno do GTFS.
            _achadoNaoConfirmado++;
            // Subgrupo seguro avaliado agora, sem saber o retorno: e o
            // recorte que um dia poderia ser exibido, medido a parte.
            var recusa = ItsPonteFiltroSeguro.Avaliar(new ItsPonteCandidata(
                candidato.Linha, achado.ServicoMapeado,
                candidato.DirectionTexto, candidato.SentidoId is not null,
                achado.SentidoZirix, candidato.Progresso,
                candidato.Latitude, candidato.Longitude,
                candidato.TimestampGps,
                achado.Latitude, achado.Longitude, achado.GpsEm, agora));
            _seguraAvaliadas++;
            switch (recusa)
            {
                case ItsPonteRecusa.Nenhuma: _seguras++; break;
                case ItsPonteRecusa.Linha: _seguraRecusadaLinha++; break;
                case ItsPonteRecusa.Sentido: _seguraRecusadaSentido++; break;
                case ItsPonteRecusa.Progresso:
                    _seguraRecusadaProgresso++; break;
                case ItsPonteRecusa.Gps: _seguraRecusadaGps++; break;
            }
            // Regra congelada avaliada na mesma consulta, com os
            // limiares fixos de ItsPonteRegraCongelada. So contagem:
            // a ponte continua nao publicada como todas as outras.
            var recusaCongelada = ItsPonteRegraCongelada.Avaliar(
                new ItsPonteCongeladaCandidata(
                    candidato.EpisodioDesde is { } episodioDesde
                        ? Math.Max(0, (agora - episodioDesde).TotalSeconds)
                        : 0,
                    candidato.Linha, achado.ServicoMapeado,
                    candidato.DirectionTexto, candidato.SentidoId is not null,
                    achado.SentidoZirix, candidato.Progresso,
                    achado.GpsEm, agora));
            _congeladaAvaliadas++;
            switch (recusaCongelada)
            {
                case ItsPonteCongeladaRecusa.Nenhuma: _congeladas++; break;
                case ItsPonteCongeladaRecusa.Ausencia:
                    _congeladaRecusadaAusencia++; break;
                case ItsPonteCongeladaRecusa.Linha:
                    _congeladaRecusadaLinha++; break;
                case ItsPonteCongeladaRecusa.Sentido:
                    _congeladaRecusadaSentido++; break;
                case ItsPonteCongeladaRecusa.Progresso:
                    _congeladaRecusadaProgresso++; break;
                case ItsPonteCongeladaRecusa.Gps:
                    _congeladaRecusadaGps++; break;
            }
            var faixas = ItsPonteEstratos.Classificar(
                candidato.Tipo,
                candidato.EpisodioDesde is { } desde
                    ? Math.Max(0, (agora - desde).TotalSeconds) : 0,
                candidato.Progresso, achado.FornecedorPosicao,
                achado.SentidoZirix is not null, achado.SentidoGpsEm, agora);
            _ponteEstratos.RegistrarEntrada(faixas,
                recusa == ItsPonteRecusa.Nenhuma);
            veiculo.PontePendente = new Ponte
            {
                LinhaEsperada = candidato.Linha,
                SentidoIts = achado.SentidoZirix,
                SentidoAnteriorId = candidato.SentidoId,
                DirectionAnterior = candidato.DirectionTexto,
                ProgressoAnterior = candidato.Progresso,
                LatitudeIts = achado.Latitude,
                LongitudeIts = achado.Longitude,
                GpsItsEm = achado.GpsEm,
                ConsultadaEm = agora,
                Segura = recusa == ItsPonteRecusa.Nenhuma,
                Congelada = recusaCongelada == ItsPonteCongeladaRecusa.Nenhuma,
                Faixas = faixas,
            };
        }
    }

    private async Task ConsultarControleAsync(Candidato episodio,
        DateTimeOffset agora, CancellationToken ct)
    {
        Candidato? controle;
        lock (_gate)
        {
            var saudaveis = _veiculos
                .Where(x => x.Value.Presente && x.Value.SentidoId is not null
                    && x.Key != episodio.Ordem
                    && (x.Value.UltimoControleEm is null
                        || agora - x.Value.UltimoControleEm
                            > TimeSpan.FromMinutes(10)))
                .Select(x => CandidatoDe(x.Key, x.Value, agora))
                .ToList();
            var mesmaLinha = saudaveis
                .Where(x => string.Equals(x.Linha, episodio.Linha,
                    StringComparison.OrdinalIgnoreCase)).ToList();
            var pool = mesmaLinha.Count > 0 ? mesmaLinha : saudaveis;
            controle = pool.Count == 0 ? null
                : pool[Math.Min(pool.Count - 1, (int)(_sorteio() * pool.Count))];
            if (controle is not null)
                _veiculos[controle.Ordem].UltimoControleEm = agora;
        }
        if (controle is null) return;
        await ConsultarAsync(controle, agora, controle: true, ct);
    }

    // Consulta m-1; vazio com providers ok tenta m-2. Provider incompleto e
    // falha nao viram "nao achado" e nao gastam a segunda consulta.
    private async Task<(Achado? Achado, bool Finalizar)> ConsultarAsync(Candidato candidato,
        DateTimeOffset agora, bool controle, CancellationToken ct)
    {
        var minuto = new DateTimeOffset(agora.Year, agora.Month, agora.Day,
            agora.Hour, agora.Minute, 0, TimeSpan.Zero);
        for (var tentativa = 0; tentativa < 2; tentativa++)
        {
            if (tentativa == 1 && Orcamento(agora) <= 0) return (null, false);
            ItsDirecionadaResposta resposta;
            try
            {
                await RespeitarIntervaloAsync(agora, ct);
                lock (_gate)
                {
                    _consultas.Add(agora);
                    _consultasHttp++;
                    _ultimaConsultaEm = agora;
                    if (controle) _consultasControle++; else _consultasEpisodio++;
                    if (tentativa == 0) _consultasM1++; else _consultasM2++;
                }
                using var timeout = new CancellationTokenSource(
                    TimeSpan.FromSeconds(options.TimeoutConsultaSegundos));
                using var linked = CancellationTokenSource
                    .CreateLinkedTokenSource(ct, timeout.Token);
                resposta = await client.ConsultarAsync(
                    candidato.Ordem, minuto.AddMinutes(-1 - tentativa), linked.Token);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                lock (_gate) _falhasTimeout++;
                return (null, false);
            }
            catch (HttpRequestException ex)
            {
                lock (_gate)
                {
                    _falhasHttp++;
                    if (ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
                    {
                        _falhas429++;
                        _pausadoAte = agora.AddMinutes(5);
                    }
                }
                return (null, false);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                lock (_gate) _falhasHttp++;
                return (null, false);
            }
            var resultado = Classificar(resposta, candidato, agora, controle,
                out var vazioComProvidersOk);
            if (resultado is not null) return (resultado, true);
            // Provider incompleto: nao e nao achado e pode tentar de novo.
            if (!vazioComProvidersOk) return (null, false);
            if (tentativa == 1)
            {
                lock (_gate)
                {
                    if (controle) _naoAchadoControle++;
                    else _naoAchadoEpisodio++;
                }
                return (null, true);
            }
        }
        return (null, false);
    }

    private async Task RespeitarIntervaloAsync(DateTimeOffset agora,
        CancellationToken ct)
    {
        DateTimeOffset? ultima;
        lock (_gate) ultima = _ultimaConsultaEm;
        if (ultima is null || options.IntervaloMinimoEntreConsultasMs <= 0) return;
        var espera = TimeSpan.FromMilliseconds(
                options.IntervaloMinimoEntreConsultasMs) - (agora - ultima.Value);
        if (espera > TimeSpan.Zero) await _atraso(espera, ct);
    }

    private Achado? Classificar(ItsDirecionadaResposta resposta,
        Candidato candidato, DateTimeOffset agora, bool controle,
        out bool vazioComProvidersOk)
    {
        vazioComProvidersOk = false;
        lock (_gate)
        {
            foreach (var (provider, status) in resposta.ProvidersStatus)
            {
                var chave = $"{provider.Trim().ToLowerInvariant()}=" +
                    $"{status?.Trim().ToLowerInvariant()}";
                _providersStatus[chave] =
                    _providersStatus.GetValueOrDefault(chave) + 1;
            }
            var esperados = new[] { "zirix", "conecta" };
            var estados = esperados.Select(provider => resposta.ProvidersStatus
                .Where(x => string.Equals(x.Key.Trim(), provider,
                    StringComparison.OrdinalIgnoreCase))
                .Select(x => x.Value?.Trim().ToLowerInvariant())
                .FirstOrDefault()).ToArray();
            if (estados.Any(x => x != "ok"))
            {
                _providerIncompleto++;
                if (estados.Any(x => x == "pending")) _providerPending++;
                return null;
            }
            _registrosBrutos += resposta.Registros.Count;
            var doVeiculo = resposta.Registros
                .Where(x => string.Equals(x.IdVeiculo?.Trim(), candidato.Ordem,
                    StringComparison.OrdinalIgnoreCase)).ToList();
            _outroVeiculo += resposta.Registros.Count - doVeiculo.Count;
            if (doVeiculo.Count == 0)
            {
                vazioComProvidersOk = true;
                return null;
            }
            // Dedupe por veiculo+fornecedor, mantendo o datetime mais novo.
            var validos = new List<(GpsDatarioVehicleDto Registro,
                string Fornecedor, DateTimeOffset GpsEm)>();
            foreach (var registro in doVeiculo)
            {
                if (!ItsCurrentGpsSource.TryTimestamp(registro.Datetime, out var gpsEm)
                    || registro.Latitude is null || registro.Longitude is null)
                {
                    _invalidos++;
                    continue;
                }
                validos.Add((registro,
                    registro.Fornecedor?.Trim().ToLowerInvariant() ?? "outro",
                    gpsEm));
            }
            if (validos.Count == 0)
                return new Achado(false, 0, 0, agora, null, null);
            var dedupe = validos
                .GroupBy(x => x.Fornecedor)
                .Select(g => g.OrderByDescending(x => x.GpsEm).First())
                .ToList();
            _registrosDedupe += dedupe.Count;
            _duplicados += validos.Count - dedupe.Count;
            var posicao = dedupe.OrderByDescending(x => x.GpsEm).First();
            if (posicao.Fornecedor == "zirix") _posZirix++;
            else if (posicao.Fornecedor == "conecta") _posConecta++;
            else _posOutro++;
            // Sentido so vem da zirix: o mais recente dela, com origem e
            // idade proprios, mesmo se a posicao mais nova for da conecta.
            var registroSentido = validos
                .Where(x => x.Fornecedor == "zirix"
                    && SentidoTexto(x.Registro.Sentido) is not null)
                .OrderByDescending(x => x.GpsEm)
                .FirstOrDefault();
            var sentidoZirix = registroSentido.Registro is null
                ? null : SentidoTexto(registroSentido.Registro.Sentido);
            DateTimeOffset? sentidoGpsEm = registroSentido.Registro is null
                ? null : registroSentido.GpsEm;
            if (sentidoZirix is not null) _sentidoPresente++;
            else _sentidoAusente++;
            var conecta = validos.Where(x => x.Fornecedor == "conecta")
                .OrderByDescending(x => x.GpsEm).ToList();
            if (conecta.Any(x => !string.IsNullOrWhiteSpace(x.Registro.RouteId)))
                _routeConecta++;
            // trip_id da conecta nao e identidade de viagem: contado e ignorado.
            if (conecta.Any(x => !string.IsNullOrWhiteSpace(x.Registro.TripId)))
                _tripIgnorado++;
            var servicoBruto = posicao.Registro.Servico?.Trim().ToUpperInvariant();
            var servico = MapearServico(servicoBruto);
            if (servicoBruto == "SN884") _sn884++;
            var latitude = posicao.Registro.Latitude!.Value;
            var longitude = posicao.Registro.Longitude!.Value;
            var idadeSegundos = (agora - posicao.GpsEm).TotalSeconds;
            var distancia = DistanciaMetros(candidato.Latitude,
                candidato.Longitude, latitude, longitude);
            if (controle)
            {
                _controleAchado++;
                if (distancia <= 100) _dist100++;
                else if (distancia <= 300) _dist300++;
                else if (distancia <= 1000) _dist1000++;
                else _distMais++;
                _distSoma += distancia;
                var atrasoSegundos = Math.Max(0, idadeSegundos);
                if (atrasoSegundos <= 30) _atraso30++;
                else if (atrasoSegundos <= 90) _atraso90++;
                else _atrasoMais++;
                _atrasoSoma += atrasoSegundos;
                if (sentidoZirix is null || candidato.DirectionTexto is null)
                    _sentidoControleAusente++;
                else if (sentidoZirix == candidato.DirectionTexto)
                    _sentidoConfere++;
                else _sentidoDivergue++;
            }
            var util = true;
            if (idadeSegundos > options.GpsUtilMaxSegundos)
            {
                _gpsVelho++;
                util = false;
            }
            if (idadeSegundos < -5)
            {
                _gpsFuturo++;
                util = false;
            }
            if (!CoordenadaValida(latitude, longitude)
                || posicao.Registro.Velocidade is > 140 or < 0)
            {
                _gpsIncoerente++;
                util = false;
            }
            if (servico is null || !string.Equals(servico, candidato.Linha,
                    StringComparison.OrdinalIgnoreCase))
            {
                // Servico divergente e fantasma potencial, nunca sucesso.
                _servicoDivergente++;
                util = false;
            }
            var decorrido = Math.Abs(
                (posicao.GpsEm - candidato.TimestampGps).TotalSeconds);
            if (distancia > 1000 + decorrido * 30)
            {
                _gpsIncoerente++;
                util = false;
            }
            if (util)
            {
                _gpsUtil++;
                if (controle) _controleUtil++;
            }
            return new Achado(util, latitude, longitude, posicao.GpsEm,
                sentidoZirix, servico, posicao.Fornecedor, sentidoGpsEm);
        }
    }

    // Mesmo mapa exato do operacional (SN884 vira 884, sem remover
    // prefixo generico).
    internal static string? MapearServico(string? servico) =>
        ItsServicoCodigo.Mapear(servico);

    internal static string? SentidoTexto(string? sentido) =>
        sentido?.Trim().ToLowerInvariant() switch
        {
            "ida" => "ida",
            "volta" => "volta",
            _ => null,
        };

    internal static string? DirectionTexto(string? directionId) =>
        directionId?.Trim() switch
        {
            "0" => "ida",
            "1" => "volta",
            _ => SentidoTexto(directionId),
        };

    private static bool EhOnibus(PosicaoVeiculoDto posicao) =>
        string.Equals(posicao.TipoRota, "onibus", StringComparison.OrdinalIgnoreCase)
        || string.Equals(posicao.ModalFonte, "ONIBUS", StringComparison.OrdinalIgnoreCase)
        || string.Equals(posicao.ModalFonte, "BUS", StringComparison.OrdinalIgnoreCase);

    private static bool CoordenadaValida(double latitude, double longitude) =>
        double.IsFinite(latitude) && double.IsFinite(longitude)
        && latitude is >= -34 and <= 6 && longitude is >= -74 and <= -34
        && latitude != 0 && longitude != 0;

    internal static double DistanciaMetros(double lat1, double lon1,
        double lat2, double lon2)
    {
        const double raio = 6371000;
        var dLat = (lat2 - lat1) * Math.PI / 180;
        var dLon = (lon2 - lon1) * Math.PI / 180;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
            + Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180)
            * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * raio * Math.Asin(Math.Sqrt(a));
    }

    public ItsDirecionadaShadowEstado Estado(DateTimeOffset agora)
    {
        lock (_gate)
        {
            Expirar(agora);
            _consultas.RemoveAll(x => agora - x > TimeSpan.FromSeconds(60));
            return new ItsDirecionadaShadowEstado(
                Ativo, options.Enabled,
                options.Valid() && !options.ConfiguracaoInvalida,
                _pausadoFallback, _ciclos, _ciclosPausados, _veiculos.Count,
                _veiculos.Values.Count(x => x.EpisodioDesde is not null
                    && x.EpisodioSumiu),
                _veiculos.Values.Count(x => x.EpisodioDesde is not null
                    && !x.EpisodioSumiu),
                _veiculos.Values.Count(x => Elegivel(x, agora)),
                _veiculos.Values.Count(x => x.PontePendente is not null),
                _overflow, _consultasHttp, _consultasEpisodio,
                _consultasControle, _consultasM1, _consultasM2,
                _consultas.Count, _rodadasSemOrcamento,
                _naoAchadoEpisodio, _naoAchadoControle,
                _providerIncompleto, _providerPending,
                _falhasHttp, _falhasTimeout, _falhas429,
                _registrosBrutos, _registrosDedupe, _duplicados,
                _outroVeiculo, _invalidos, _posZirix, _posConecta, _posOutro,
                _sentidoPresente, _sentidoAusente, _routeConecta, _tripIgnorado,
                _sn884, _servicoDivergente, _gpsUtil, _gpsVelho, _gpsFuturo,
                _gpsIncoerente, _achadoNaoConfirmado, _achadoInutil,
                _ponteCorreta, _ponteErrada, _ponteErradaLinha,
                _ponteErradaSentido, _ponteErradaProgresso,
                _ponteErradaDistancia, _ponteSemRetorno,
                _controleAchado, _controleUtil, _dist100, _dist300, _dist1000,
                _distMais, _distSoma, _atraso30, _atraso90, _atrasoMais,
                _atrasoSoma, _sentidoConfere, _sentidoDivergue,
                _sentidoControleAusente, _ultimaConsultaEm, _ultimoCicloEm,
                _estratos.OrderBy(x => x.Key, StringComparer.Ordinal)
                    .Select(x => new ItsDirecionadaEstratoEstado(
                        x.Key.Split('|')[0], x.Key.Split('|')[1],
                        x.Value.Elegiveis, x.Value.Consultados)).ToArray(),
                new Dictionary<string, long>(_providersStatus,
                    StringComparer.OrdinalIgnoreCase),
                new ItsPonteSeguraEstado(
                    _seguraAvaliadas, _seguras, _seguraRecusadaLinha,
                    _seguraRecusadaSentido, _seguraRecusadaProgresso,
                    _seguraRecusadaGps,
                    _veiculos.Values.Count(
                        x => x.PontePendente is { Segura: true }),
                    _seguraCorreta, _seguraErrada, _seguraErradaLinha,
                    _seguraErradaSentido, _seguraErradaProgresso,
                    _seguraErradaDistancia, _seguraSemRetorno),
                _ponteEstratos.Estado(),
                new ItsPonteCongeladaEstado(
                    _congeladaAvaliadas, _congeladas,
                    _congeladaRecusadaAusencia, _congeladaRecusadaLinha,
                    _congeladaRecusadaSentido, _congeladaRecusadaProgresso,
                    _congeladaRecusadaGps,
                    _veiculos.Values.Count(
                        x => x.PontePendente is { Congelada: true }),
                    _congeladaCorreta, _congeladaErrada,
                    _congeladaErradaLinha, _congeladaErradaSentido,
                    _congeladaErradaProgresso, _congeladaErradaDistancia,
                    _congeladaSemRetorno));
        }
    }
}

// Worker da sombra: serializado, fora do ciclo do polling. Desligado, so
// dorme; ligado, qualquer falha aqui nunca derruba o operacional.
public sealed class ItsDirecionadaShadowWorker(
    ItsDirecionadaShadowService service,
    ILogger<ItsDirecionadaShadowWorker>? logger = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (service.Ativo)
                    await service.ExecutarRodadaAsync(
                        DateTimeOffset.UtcNow, stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "ITS direcionada shadow: rodada falhou");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
