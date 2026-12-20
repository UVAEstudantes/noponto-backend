using NoPonto.Application.EventosParada;

namespace NoPonto.Application.GPS;

// Shadow do ETA exibido hoje: captura a previsao, fecha no cruzamento
// observado e dobra o erro em agregados. Nao altera nenhuma resposta.
// Orcamento pensado para o servidor caseiro: pendentes limitados em
// memoria, agregados gravados em lote e coleta que para sozinha no teto.
public sealed class EtaShadowOptions
{
    public bool Enabled { get; set; }
    // Linhas sempre amostradas; as demais entram pela amostra deterministica.
    // Maior massa historica mais 838, 855 e 884, de uso frequente. O binder
    // de configuracao soma o array do appsettings ao padrao da classe, entao
    // a atribuicao deduplica preservando a ordem.
    private string[] _linhasAmostradas =
        ["621", "862", "371", "622", "852", "866", "863", "SP805", "652", "872",
         "838", "855", "884"];
    public string[] LinhasAmostradas
    {
        get => _linhasAmostradas;
        set => _linhasAmostradas = (value ?? [])
            .Where(linha => !string.IsNullOrWhiteSpace(linha))
            .Select(linha => linha.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
    public int AmostraOutrasLinhasPercentual { get; set; } = 10;
    public int MaxPendentes { get; set; } = 2000;
    public int MaxVeiculosIdentidade { get; set; } = 5000;
    public int HorizonteMaximoMinutos { get; set; } = 60;
    public int ExpiracaoAposEstimativaMinutos { get; set; } = 10;
    public int IntervaloCapturaSegundos { get; set; } = 60;
    public int OrcamentoMb { get; set; } = 250;
    public int FlushSegundos { get; set; } = 60;
    // Coleta automatica: worker consulta paradas em rotacao pelo mesmo
    // caminho da folha de chegadas, sem depender de usuario olhando parada.
    // Orcamento de paradas por ciclo pensado para o servidor caseiro: cada
    // parada consultada captura os veiculos a caminho dela, entao poucas
    // paradas por minuto ja geram amostra de sobra sem saturar pendentes.
    public bool ColetaAutomatica { get; set; } = true;
    public int IntervaloColetaSegundos { get; set; } = 60;
    public int MaxParadasPorCiclo { get; set; } = 8;
    public int OrcamentoCicloSegundos { get; set; } = 20;
    // Retencao da serie temporal por hora; depois disso o balde e podado no
    // flush. Noventa dias de hora cabem folgados no teto de 250 MB.
    public int SerieRetencaoDias { get; set; } = 90;
    // Marcado na subida quando Enabled veio ligado com limite invalido, para
    // a leitura admin distinguir desligado de configuracao recusada.
    public bool ConfiguracaoInvalida { get; set; }

    public bool Valid() =>
        AmostraOutrasLinhasPercentual is >= 0 and <= 100
        && MaxPendentes is >= 10 and <= 20000
        && MaxVeiculosIdentidade is >= 100 and <= 50000
        && HorizonteMaximoMinutos is >= 5 and <= 240
        && ExpiracaoAposEstimativaMinutos is >= 1 and <= 120
        && IntervaloCapturaSegundos is >= 5 and <= 3600
        && OrcamentoMb is >= 1 and <= 4096
        && FlushSegundos is >= 10 and <= 3600
        && IntervaloColetaSegundos is >= 15 and <= 3600
        && MaxParadasPorCiclo is >= 1 and <= 64
        && OrcamentoCicloSegundos is >= 5 and <= 120
        && SerieRetencaoDias is >= 7 and <= 730
        && LinhasAmostradas is { Length: <= 100 };
}

// Ponto da serie temporal: balde de uma hora no horario do Rio, por linha e
// horizonte, com histograma do erro absoluto para p90 aproximado sem guardar
// previsao individual. Bordas em segundos; o ultimo bin e aberto.
public sealed record EtaShadowSeriePonto(
    DateTimeOffset HoraInicioUtc, string CodigoLinha, string Horizonte,
    long Capturadas, long SemPrevisao, long Fechadas, long SemDesfecho,
    double SomaErroSegundos, double SomaErroAbsolutoSegundos,
    long Acerto2Min, long Acerto5Min, long SaltosAcima5Min, long ComparacoesSalto,
    long AtualizacoesSemSentido, long PerdasIdentidade, double SegundosInvisivel,
    long[] HistogramaErroAbsoluto)
{
    public static readonly double[] BordasHistograma =
        [30, 60, 120, 180, 300, 450, 600, 900, 1200, 1800, 3600];

    public static int BinDe(double erroAbsolutoSegundos)
    {
        for (var i = 0; i < BordasHistograma.Length; i++)
            if (erroAbsolutoSegundos <= BordasHistograma[i]) return i;
        return BordasHistograma.Length;
    }

    // p90 aproximado pelo histograma: interpola dentro do bin onde cai o
    // percentil. No bin aberto devolve a borda inferior, leitura honesta de
    // "pelo menos isso".
    public static double? P90(long[] histograma)
    {
        var total = histograma.Sum();
        if (total == 0) return null;
        var alvo = 0.9 * total;
        long acumulado = 0;
        for (var i = 0; i < histograma.Length; i++)
        {
            if (acumulado + histograma[i] < alvo) { acumulado += histograma[i]; continue; }
            var inferior = i == 0 ? 0 : BordasHistograma[i - 1];
            if (i >= BordasHistograma.Length) return inferior;
            var fracao = histograma[i] > 0 ? (alvo - acumulado) / histograma[i] : 0;
            return Math.Round(inferior + fracao * (BordasHistograma[i] - inferior), 1);
        }
        return null;
    }
}

public sealed record EtaShadowCelula(
    string Metodo, string CodigoLinha, string Horizonte, string TipoDia, string Faixa,
    long Capturadas, long SemPrevisao, long Fechadas, long SemDesfecho,
    double SomaErroSegundos, double SomaErroAbsolutoSegundos, double SomaQuadradosErro,
    long Acerto1Min, long Acerto2Min, long Acerto5Min, long DentroIntervaloIncerteza,
    long SaltosAcima3Min, long SaltosAcima5Min, long ComparacoesSalto,
    long AtualizacoesSemSentido, long PerdasIdentidade, double SegundosInvisivel);

public sealed class EtaShadowService(EtaShadowOptions options)
{
    private sealed record Pendente(string Veiculo, Guid OcorrenciaId, string CodigoLinha,
        string Horizonte, string TipoDia, string Faixa, DateTimeOffset CapturadaEm,
        DateTimeOffset EstimadaPara);

    private sealed class Acumulador
    {
        public long Capturadas, SemPrevisao, Fechadas, SemDesfecho;
        public double SomaErro, SomaAbs, SomaQuadrados;
        public long Acerto1, Acerto2, Acerto5, DentroIntervalo;
        public long Saltos3, Saltos5, ComparacoesSalto;
        public long SemSentido, PerdasIdentidade;
        public double SegundosInvisivel;
        public readonly long[] Histograma = new long[EtaShadowSeriePonto.BordasHistograma.Length + 1];
    }

    private readonly object _gate = new();
    private readonly Dictionary<(string, string, string, string, string), Acumulador> _celulas = new();
    private readonly Dictionary<(DateTimeOffset, string, string), Acumulador> _serie = new();
    private readonly List<Pendente> _pendentes = [];
    private readonly Dictionary<(string, Guid), DateTimeOffset> _ultimaCaptura = new();
    private readonly Dictionary<(string, Guid), DateTimeOffset> _ultimaEstimativa = new();
    private readonly Dictionary<string, (bool ComSentido, DateTimeOffset Desde)> _identidade = new(StringComparer.OrdinalIgnoreCase);
    private long _descartesOverflow;
    private volatile bool _paradoPorTeto;
    private readonly DateTimeOffset _iniciadoEm = DateTimeOffset.UtcNow;
    private long _capturadasProcesso, _semPrevisaoProcesso, _fechadasProcesso, _semDesfechoProcesso;
    private DateTimeOffset? _ultimaCapturaEm, _ultimoFechamentoEm, _ultimaExpiracaoEm;
    private DateTimeOffset? _ultimaObservacaoIdentidadeEm;
    private DateTimeOffset? _ultimoFlushEm, _ultimoErroFlushEm;
    private int _ultimoFlushCelulas;
    private long _totalFlushes, _ultimoTamanhoBytes;
    private string? _ultimoErroFlushTipo;
    private long _coletaCiclos, _coletaParadas, _coletaFalhas;
    private int _paradasUltimoCicloColeta;
    private DateTimeOffset? _ultimoCicloColetaEm;

    public bool Ativo => options.Enabled && options.Valid() && !_paradoPorTeto;
    public bool ParadoPorTeto => _paradoPorTeto;
    public long DescartesOverflow => Interlocked.Read(ref _descartesOverflow);
    public int Pendentes { get { lock (_gate) return _pendentes.Count; } }
    public EtaShadowOptions Options => options;

    public void PararPorTeto() => _paradoPorTeto = true;

    public void RegistrarFlush(DateTimeOffset agora, int celulas, long tamanhoBytes)
    {
        lock (_gate)
        {
            _ultimoFlushEm = agora;
            _ultimoFlushCelulas = celulas;
            _ultimoTamanhoBytes = tamanhoBytes;
            _totalFlushes++;
        }
    }

    public void RegistrarErroFlush(DateTimeOffset agora, string tipoErro)
    {
        lock (_gate)
        {
            _ultimoErroFlushEm = agora;
            _ultimoErroFlushTipo = tipoErro;
        }
    }

    // Foto da coleta automatica para a leitura admin mostrar se o worker
    // esta consultando paradas sozinho, sem depender de uso do app.
    public void RegistrarColetaAutomatica(DateTimeOffset agora, int paradas, int falhas)
    {
        lock (_gate)
        {
            _coletaCiclos++;
            _coletaParadas += paradas;
            _coletaFalhas += falhas;
            _paradasUltimoCicloColeta = paradas;
            _ultimoCicloColetaEm = agora;
        }
    }

    // Foto do estado em memoria para a leitura admin mostrar se a coleta
    // esta viva antes mesmo do proximo flush gravar no banco.
    public EtaShadowEstadoProcesso Estado()
    {
        lock (_gate)
        {
            var motivo = _paradoPorTeto ? "teto_de_disco"
                : options.ConfiguracaoInvalida ? "configuracao_invalida"
                : !options.Enabled ? "desligado"
                : !options.Valid() ? "configuracao_invalida"
                : null;
            return new EtaShadowEstadoProcesso(
                _iniciadoEm, Ativo, options.Enabled, options.Valid() && !options.ConfiguracaoInvalida,
                _paradoPorTeto, motivo, _pendentes.Count, options.MaxPendentes,
                _pendentes.Count > 0 ? _pendentes.Min(p => p.CapturadaEm) : null,
                _pendentes.Count > 0
                    ? _pendentes.Min(p => p.EstimadaPara).AddMinutes(options.ExpiracaoAposEstimativaMinutos)
                    : null,
                _celulas.Count, _identidade.Count, options.MaxVeiculosIdentidade,
                _descartesOverflow, _capturadasProcesso, _semPrevisaoProcesso,
                _fechadasProcesso, _semDesfechoProcesso, _ultimaCapturaEm,
                _ultimoFechamentoEm, _ultimaExpiracaoEm, _ultimaObservacaoIdentidadeEm,
                _ultimoFlushEm, _ultimoFlushCelulas, _totalFlushes, _ultimoTamanhoBytes,
                _ultimoErroFlushEm, _ultimoErroFlushTipo,
                _coletaCiclos, _coletaParadas, _coletaFalhas,
                _paradasUltimoCicloColeta, _ultimoCicloColetaEm);
        }
    }

    // Amostragem deterministica por veiculo: o mesmo veiculo sempre entra
    // ou sempre fica fora, sem sorteio a cada captura.
    internal bool Amostrado(string codigoLinha, string veiculo)
    {
        if (options.LinhasAmostradas.Contains(codigoLinha, StringComparer.OrdinalIgnoreCase))
            return true;
        if (options.AmostraOutrasLinhasPercentual <= 0) return false;
        var hash = 2166136261u;
        foreach (var c in veiculo) { hash ^= char.ToUpperInvariant(c); hash *= 16777619u; }
        return hash % 100 < (uint)options.AmostraOutrasLinhasPercentual;
    }

    internal static string HorizonteDe(double minutos) => minutos switch
    {
        < 2 => "0-2", < 5 => "2-5", < 10 => "5-10", < 20 => "10-20", _ => "20+"
    };

    // Faixas no horario do Rio, nao em UTC.
    internal static (string TipoDia, string Faixa) PeriodoDe(DateTimeOffset instante)
    {
        var rio = TimeZoneInfo.ConvertTime(instante,
            TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"));
        var tipo = rio.DayOfWeek switch
        {
            DayOfWeek.Saturday => "sabado",
            DayOfWeek.Sunday => "domingo",
            _ => "util"
        };
        var faixa = rio.Hour switch
        {
            < 5 => "madrugada", < 9 => "pico_manha", < 12 => "manha",
            < 16 => "tarde", < 20 => "pico_tarde", _ => "noite"
        };
        return (tipo, faixa);
    }

    private Acumulador Celula(string linha, string horizonte, string tipoDia, string faixa)
    {
        var chave = ("atual", linha, horizonte, tipoDia, faixa);
        if (!_celulas.TryGetValue(chave, out var celula))
            _celulas[chave] = celula = new Acumulador();
        return celula;
    }

    // Inicio da hora no horario do Rio, devolvido em UTC para gravar.
    internal static DateTimeOffset HoraRioDe(DateTimeOffset instante)
    {
        var rio = TimeZoneInfo.ConvertTime(instante,
            TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"));
        var inicio = new DateTimeOffset(rio.Year, rio.Month, rio.Day, rio.Hour, 0, 0, rio.Offset);
        return inicio.ToUniversalTime();
    }

    private Acumulador Serie(DateTimeOffset instante, string linha, string horizonte)
    {
        // Serie so das linhas sempre amostradas; o resto soma na sentinela
        // de rede, para o numero de baldes ficar limitado no servidor.
        if (!options.LinhasAmostradas.Contains(linha, StringComparer.OrdinalIgnoreCase))
            linha = "*";
        var chave = (HoraRioDe(instante), linha, horizonte);
        if (!_serie.TryGetValue(chave, out var ponto))
            _serie[chave] = ponto = new Acumulador();
        return ponto;
    }

    // Captura o numero final exibido. Fora do caminho da resposta: qualquer
    // falha aqui e engolida pelo chamador e nunca muda o evento.
    public void Capturar(IReadOnlyList<EventoParadaDto> eventos, DateTimeOffset agora)
    {
        if (!Ativo) return;
        lock (_gate)
        {
            foreach (var evento in eventos)
            {
                if (evento.VehicleId is not { Length: > 0 } veiculo) continue;
                if (!Amostrado(evento.CodigoLinha, veiculo)) continue;
                var chaveCaptura = (veiculo, evento.OcorrenciaParadaPadraoId);
                if (_ultimaCaptura.TryGetValue(chaveCaptura, out var ultima)
                    && agora - ultima < TimeSpan.FromSeconds(options.IntervaloCapturaSegundos))
                    continue;
                if (_ultimaCaptura.Count >= options.MaxPendentes * 2) _ultimaCaptura.Clear();
                _ultimaCaptura[chaveCaptura] = agora;
                var (tipoDia, faixa) = PeriodoDe(agora);
                if (evento.EstimatedAt is not { } estimada)
                {
                    Celula(evento.CodigoLinha, "sem_previsao", tipoDia, faixa).SemPrevisao++;
                    Serie(agora, evento.CodigoLinha, "sem_previsao").SemPrevisao++;
                    _semPrevisaoProcesso++;
                    _ultimaCapturaEm = agora;
                    continue;
                }
                var horizonteMin = (estimada - agora).TotalMinutes;
                if (horizonteMin < 0 || horizonteMin > options.HorizonteMaximoMinutos) continue;
                var horizonte = HorizonteDe(horizonteMin);
                var celula = Celula(evento.CodigoLinha, horizonte, tipoDia, faixa);
                celula.Capturadas++;
                var serieCaptura = Serie(agora, evento.CodigoLinha, horizonte);
                serieCaptura.Capturadas++;
                _capturadasProcesso++;
                _ultimaCapturaEm = agora;
                if (_ultimaEstimativa.TryGetValue(chaveCaptura, out var anterior))
                {
                    var salto = Math.Abs((estimada - anterior).TotalMinutes);
                    celula.ComparacoesSalto++;
                    serieCaptura.ComparacoesSalto++;
                    if (salto > 3) celula.Saltos3++;
                    if (salto > 5) { celula.Saltos5++; serieCaptura.Saltos5++; }
                }
                if (_ultimaEstimativa.Count >= options.MaxPendentes * 2) _ultimaEstimativa.Clear();
                _ultimaEstimativa[chaveCaptura] = estimada;
                if (_pendentes.Count >= options.MaxPendentes)
                {
                    Interlocked.Increment(ref _descartesOverflow);
                    continue;
                }
                _pendentes.Add(new Pendente(veiculo, evento.OcorrenciaParadaPadraoId,
                    evento.CodigoLinha, horizonte, tipoDia, faixa, agora, estimada));
            }
        }
    }

    // Fecha pendentes com o cruzamento observado que ja nasce no pipeline.
    // O cruzamento e interpolado, entao o erro carrega a marca de dentro ou
    // fora do intervalo entre passagem interpolada e GPS da amostra.
    public void Fechar(IReadOnlyList<EventoViagem> eventos)
    {
        if (!options.Enabled) return;
        var passagens = eventos.Where(e => e.Tipo == "PassagemParada"
            && e.OcorrenciaParadaPadraoId.HasValue && e.TimestampPassagem.HasValue).ToArray();
        if (passagens.Length == 0) return;
        lock (_gate)
        {
            foreach (var passagem in passagens)
            {
                var cruzamento = passagem.TimestampPassagem!.Value;
                for (var i = _pendentes.Count - 1; i >= 0; i--)
                {
                    var pendente = _pendentes[i];
                    if (!string.Equals(pendente.Veiculo, passagem.OrdemVeiculo, StringComparison.OrdinalIgnoreCase)
                        || pendente.OcorrenciaId != passagem.OcorrenciaParadaPadraoId!.Value
                        || pendente.CapturadaEm > cruzamento)
                        continue;
                    _pendentes.RemoveAt(i);
                    var erro = (cruzamento - pendente.EstimadaPara).TotalSeconds;
                    var celula = Celula(pendente.CodigoLinha, pendente.Horizonte,
                        pendente.TipoDia, pendente.Faixa);
                    celula.Fechadas++;
                    var serieFecho = Serie(cruzamento, pendente.CodigoLinha, pendente.Horizonte);
                    serieFecho.Fechadas++;
                    _fechadasProcesso++;
                    _ultimoFechamentoEm = cruzamento;
                    celula.SomaErro += erro;
                    celula.SomaAbs += Math.Abs(erro);
                    celula.SomaQuadrados += erro * erro;
                    serieFecho.SomaErro += erro;
                    serieFecho.SomaAbs += Math.Abs(erro);
                    serieFecho.Histograma[EtaShadowSeriePonto.BinDe(Math.Abs(erro))]++;
                    if (Math.Abs(erro) <= 60) celula.Acerto1++;
                    if (Math.Abs(erro) <= 120) { celula.Acerto2++; serieFecho.Acerto2++; }
                    if (Math.Abs(erro) <= 300) { celula.Acerto5++; serieFecho.Acerto5++; }
                    if (passagem.TimestampGps is { } gps)
                    {
                        var inicio = cruzamento < gps ? cruzamento : gps;
                        var fim = cruzamento < gps ? gps : cruzamento;
                        if (pendente.EstimadaPara >= inicio && pendente.EstimadaPara <= fim)
                            celula.DentroIntervalo++;
                    }
                }
            }
        }
    }

    // Previsao que expira sem cruzamento e previsao sem desfecho, nao erro zero.
    public int Expirar(DateTimeOffset agora)
    {
        lock (_gate)
        {
            var expiradas = 0;
            for (var i = _pendentes.Count - 1; i >= 0; i--)
            {
                var pendente = _pendentes[i];
                if (agora <= pendente.EstimadaPara.AddMinutes(options.ExpiracaoAposEstimativaMinutos))
                    continue;
                _pendentes.RemoveAt(i);
                Celula(pendente.CodigoLinha, pendente.Horizonte, pendente.TipoDia, pendente.Faixa)
                    .SemDesfecho++;
                Serie(agora, pendente.CodigoLinha, pendente.Horizonte).SemDesfecho++;
                _semDesfechoProcesso++;
                _ultimaExpiracaoEm = agora;
                expiradas++;
            }
            return expiradas;
        }
    }

    // Contadores de identidade entre as APIs: veiculo que tinha sentido e
    // passa a atualizar sem sentido fica invisivel para o Radar.
    public void ObservarIdentidade(IReadOnlyList<PosicaoVeiculoDto> posicoes, DateTimeOffset agora)
    {
        if (!Ativo) return;
        lock (_gate)
        {
            var (tipoDia, faixa) = PeriodoDe(agora);
            if (posicoes.Count > 0) _ultimaObservacaoIdentidadeEm = agora;
            foreach (var posicao in posicoes)
            {
                if (string.IsNullOrWhiteSpace(posicao.Ordem)) continue;
                var comSentido = posicao.SentidoId is { } sentido && sentido != Guid.Empty;
                if (!_identidade.TryGetValue(posicao.Ordem, out var anterior))
                {
                    if (_identidade.Count >= options.MaxVeiculosIdentidade) continue;
                    _identidade[posicao.Ordem] = (comSentido, agora);
                    continue;
                }
                if (anterior.ComSentido && !comSentido)
                {
                    var celula = Celula(posicao.CodigoLinha ?? "", "identidade", tipoDia, faixa);
                    celula.SemSentido++;
                    celula.PerdasIdentidade++;
                    var serieIdentidade = Serie(agora, posicao.CodigoLinha ?? "", "identidade");
                    serieIdentidade.SemSentido++;
                    serieIdentidade.PerdasIdentidade++;
                    _identidade[posicao.Ordem] = (false, agora);
                }
                else if (!anterior.ComSentido && comSentido)
                {
                    var celula = Celula(posicao.CodigoLinha ?? "", "identidade", tipoDia, faixa);
                    celula.SegundosInvisivel += Math.Max(0, (agora - anterior.Desde).TotalSeconds);
                    Serie(agora, posicao.CodigoLinha ?? "", "identidade").SegundosInvisivel +=
                        Math.Max(0, (agora - anterior.Desde).TotalSeconds);
                    _identidade[posicao.Ordem] = (true, agora);
                }
                else if (!comSentido)
                {
                    Celula(posicao.CodigoLinha ?? "", "identidade", tipoDia, faixa).SemSentido++;
                    Serie(agora, posicao.CodigoLinha ?? "", "identidade").SemSentido++;
                }
            }
        }
    }

    // Drena os deltas acumulados para gravacao em lote.
    public IReadOnlyList<EtaShadowCelula> Drenar()
    {
        lock (_gate)
        {
            var resultado = _celulas.Select(par => new EtaShadowCelula(
                par.Key.Item1, par.Key.Item2, par.Key.Item3, par.Key.Item4, par.Key.Item5,
                par.Value.Capturadas, par.Value.SemPrevisao, par.Value.Fechadas,
                par.Value.SemDesfecho, par.Value.SomaErro, par.Value.SomaAbs,
                par.Value.SomaQuadrados, par.Value.Acerto1, par.Value.Acerto2,
                par.Value.Acerto5, par.Value.DentroIntervalo, par.Value.Saltos3,
                par.Value.Saltos5, par.Value.ComparacoesSalto, par.Value.SemSentido,
                par.Value.PerdasIdentidade, par.Value.SegundosInvisivel)).ToArray();
            _celulas.Clear();
            return resultado;
        }
    }

    // Drena os deltas da serie temporal para gravacao em lote.
    public IReadOnlyList<EtaShadowSeriePonto> DrenarSerie()
    {
        lock (_gate)
        {
            var resultado = _serie.Select(par => new EtaShadowSeriePonto(
                par.Key.Item1, par.Key.Item2, par.Key.Item3,
                par.Value.Capturadas, par.Value.SemPrevisao, par.Value.Fechadas,
                par.Value.SemDesfecho, par.Value.SomaErro, par.Value.SomaAbs,
                par.Value.Acerto2, par.Value.Acerto5, par.Value.Saltos5,
                par.Value.ComparacoesSalto, par.Value.SemSentido,
                par.Value.PerdasIdentidade, par.Value.SegundosInvisivel,
                (long[])par.Value.Histograma.Clone())).ToArray();
            _serie.Clear();
            return resultado;
        }
    }
}

public sealed record EtaShadowEstadoProcesso(
    DateTimeOffset IniciadoEm, bool Ativo, bool Habilitado, bool ConfiguracaoValida,
    bool ParadoPorTeto, string? MotivoInativo, int Pendentes, int MaxPendentes,
    DateTimeOffset? PendenteMaisAntigaEm, DateTimeOffset? ProximaExpiracaoEm,
    int CelulasEmMemoria, int VeiculosIdentidade, int MaxVeiculosIdentidade,
    long DescartesOverflow, long CapturadasProcesso, long SemPrevisaoProcesso,
    long FechadasProcesso, long SemDesfechoProcesso, DateTimeOffset? UltimaCapturaEm,
    DateTimeOffset? UltimoFechamentoEm, DateTimeOffset? UltimaExpiracaoEm,
    DateTimeOffset? UltimaObservacaoIdentidadeEm, DateTimeOffset? UltimoFlushEm,
    int UltimoFlushCelulas, long TotalFlushes, long UltimoTamanhoBytes,
    DateTimeOffset? UltimoErroFlushEm, string? UltimoErroFlushTipo,
    long ColetaCiclos, long ColetaParadas, long ColetaFalhas,
    int ParadasUltimoCicloColeta, DateTimeOffset? UltimoCicloColetaEm);

// Totais derivados das celulas gravadas. Percentuais em 0-100; nulo quando o
// denominador ainda nao existe, para nao fingir zero onde nao ha amostra.
public sealed record EtaShadowTotais(
    long Capturadas, long SemPrevisao, long Fechadas, long SemDesfecho,
    double? CoberturaPercentual, double? TaxaFechamentoPercentual,
    double? TaxaSemDesfechoPercentual, double? ErroMedioSegundos,
    double? ErroAbsolutoMedioSegundos, double? RmseSegundos,
    long Acerto1Min, long Acerto2Min, long Acerto5Min,
    double? Acerto1MinPercentual, double? Acerto2MinPercentual,
    double? Acerto5MinPercentual, long DentroIntervaloIncerteza,
    double? DentroIntervaloIncertezaPercentual, long SaltosAcima3Min,
    long SaltosAcima5Min, long ComparacoesSalto,
    double? SaltosAcima3MinPercentual, double? SaltosAcima5MinPercentual,
    long AtualizacoesSemSentido, long PerdasIdentidade, double SegundosInvisivel,
    double? SegundosInvisivelMedioPorPerda)
{
    public static EtaShadowTotais De(IEnumerable<EtaShadowCelula> celulas)
    {
        var lista = celulas as IReadOnlyCollection<EtaShadowCelula> ?? celulas.ToArray();
        long Soma(Func<EtaShadowCelula, long> campo) => lista.Sum(campo);
        double SomaD(Func<EtaShadowCelula, double> campo) => lista.Sum(campo);
        static double? Percentual(long parte, long total) =>
            total > 0 ? Math.Round(100.0 * parte / total, 2) : null;
        var capturadas = Soma(c => c.Capturadas);
        var semPrevisao = Soma(c => c.SemPrevisao);
        var fechadas = Soma(c => c.Fechadas);
        var semDesfecho = Soma(c => c.SemDesfecho);
        var comparacoes = Soma(c => c.ComparacoesSalto);
        var perdas = Soma(c => c.PerdasIdentidade);
        var invisivel = SomaD(c => c.SegundosInvisivel);
        return new EtaShadowTotais(
            capturadas, semPrevisao, fechadas, semDesfecho,
            Percentual(capturadas, capturadas + semPrevisao),
            Percentual(fechadas, capturadas),
            Percentual(semDesfecho, fechadas + semDesfecho),
            fechadas > 0 ? Math.Round(SomaD(c => c.SomaErroSegundos) / fechadas, 1) : null,
            fechadas > 0 ? Math.Round(SomaD(c => c.SomaErroAbsolutoSegundos) / fechadas, 1) : null,
            fechadas > 0 ? Math.Round(Math.Sqrt(SomaD(c => c.SomaQuadradosErro) / fechadas), 1) : null,
            Soma(c => c.Acerto1Min), Soma(c => c.Acerto2Min), Soma(c => c.Acerto5Min),
            Percentual(Soma(c => c.Acerto1Min), fechadas),
            Percentual(Soma(c => c.Acerto2Min), fechadas),
            Percentual(Soma(c => c.Acerto5Min), fechadas),
            Soma(c => c.DentroIntervaloIncerteza),
            Percentual(Soma(c => c.DentroIntervaloIncerteza), fechadas),
            Soma(c => c.SaltosAcima3Min), Soma(c => c.SaltosAcima5Min), comparacoes,
            Percentual(Soma(c => c.SaltosAcima3Min), comparacoes),
            Percentual(Soma(c => c.SaltosAcima5Min), comparacoes),
            Soma(c => c.AtualizacoesSemSentido), perdas, Math.Round(invisivel, 1),
            perdas > 0 ? Math.Round(invisivel / perdas, 1) : null);
    }
}
