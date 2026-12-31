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
    // Regua honesta: contadores por causa observada das previsoes expiradas
    // e histograma da duracao das perdas de identidade recuperadas.
    // Desligada por padrao. Ligada, so acrescenta contadores sobre a mesma
    // amostragem: captura, fechamento e expiracao nao mudam. Ligar so depois
    // de fechar a leitura da coleta em andamento, para nao misturar reguas.
    public bool ReguaHonesta { get; set; }
    // Captura agregada de tempo de trecho entre paradas consecutivas nas
    // linhas piloto e candidato de ETA em sombra sobre a tabela de trechos,
    // pontuado nas mesmas previsoes capturadas. Desligados por padrao;
    // ligados, nao mudam captura, fechamento nem o ETA exibido. Ligar so
    // depois de fechar a leitura da coleta em andamento.
    public bool CapturaTrechos { get; set; }
    public bool CandidatoTrechos { get; set; }
    // Comparacao pareada atual x candidato x hibrido nas mesmas previsoes
    // das linhas piloto. Nasce ligada junto do candidato: sem candidato
    // nao ha pareado, e desligar aqui para so a terceira coluna.
    public bool ComparacaoPareada { get; set; } = true;
    // Contagem minima para um trecho sair do fallback e precificar pelo
    // tempo medio observado.
    public int TrechosMinContagem { get; set; } = 3;
    // Velocidade do fallback do candidato: a mesma referencia fixa de
    // 20 km/h do ETA fisico (PhysicalEtaOptions.OperationalReferenceKmh).
    public double TrechosVelocidadePadraoKmh { get; set; } = 20;
    // Teto de entradas da tabela de trechos em memoria. Linhas piloto x
    // trechos x 6 faixas x 3 tipos de dia ficam bem abaixo disso; o teto
    // existe para a tabela nunca crescer sem limite no servidor caseiro.
    public int MaxTrechosMemoria { get; set; } = 120000;
    // Adversaria barata do candidato: correcao simples de vies do ETA
    // longe, encolhendo o horizonte longo pelo fator. So pontua em
    // horizonte a partir do minimo; e o chute simples que o candidato de
    // trechos precisa bater para valer a tabela.
    public double ViesFatorHorizonteLongo { get; set; } = 0.85;
    public int ViesHorizonteMinimoMinutos { get; set; } = 10;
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
        && TrechosMinContagem is >= 1 and <= 1000
        && TrechosVelocidadePadraoKmh is >= 1 and <= 80
        && MaxTrechosMemoria is >= 1000 and <= 1000000
        && ViesFatorHorizonteLongo is >= 0.5 and <= 1.5
        && ViesHorizonteMinimoMinutos is >= 2 and <= 60
        && LinhasAmostradas is { Length: <= 100 };
}

// Baldes da duracao de uma perda de identidade recuperada, em segundos; o
// ultimo bin e aberto. A soma dos bins e o numero de perdas recuperadas, o
// denominador que faltava: PerdasIdentidade conta a perda na queda e
// SegundosInvisivel so soma na recuperacao, entao a media antiga misturava
// coortes. Perda ainda aberta nao entra no histograma (censurada).
public static class EtaShadowRegua
{
    public static readonly double[] BordasPerdaIdentidadeSegundos =
        [30, 60, 120, 180, 300, 600, 900, 1800, 3600];

    public static int BinPerdaIdentidade(double duracaoSegundos)
    {
        for (var i = 0; i < BordasPerdaIdentidadeSegundos.Length; i++)
            if (duracaoSegundos <= BordasPerdaIdentidadeSegundos[i]) return i;
        return BordasPerdaIdentidadeSegundos.Length;
    }

    public static long[] HistogramaVazio() =>
        new long[BordasPerdaIdentidadeSegundos.Length + 1];

    // Normaliza histograma vindo de celula antiga ou de fora para o tamanho
    // atual, sem inventar contagem.
    public static long[] Normalizar(long[]? histograma)
    {
        var resultado = HistogramaVazio();
        if (histograma is null) return resultado;
        Array.Copy(histograma, resultado, Math.Min(histograma.Length, resultado.Length));
        return resultado;
    }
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
    long[] HistogramaErroAbsoluto,
    long ExpiradasIdentidade = 0, long ExpiradasSentido = 0,
    long ExpiradasTerminal = 0, long ExpiradasFimServico = 0,
    long ExpiradasDesconhecida = 0, long[]? HistogramaPerdaIdentidade = null)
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
    long AtualizacoesSemSentido, long PerdasIdentidade, double SegundosInvisivel,
    long ExpiradasIdentidade = 0, long ExpiradasSentido = 0,
    long ExpiradasTerminal = 0, long ExpiradasFimServico = 0,
    long ExpiradasDesconhecida = 0, long[]? HistogramaPerdaIdentidade = null);

public sealed class EtaShadowService(EtaShadowOptions options, TrechosEtaService? trechos = null)
{
    // SentidoId e ParadaDestino so sao preenchidos com a regua ligada; com
    // ela desligada o pendente guarda exatamente o que guardava antes.
    private sealed record Pendente(string Veiculo, Guid OcorrenciaId, string CodigoLinha,
        string Horizonte, string TipoDia, string Faixa, DateTimeOffset CapturadaEm,
        DateTimeOffset EstimadaPara, Guid SentidoId, bool ParadaDestino,
        // Candidato em sombra na mesma previsao; nulo com a flag desligada
        // ou sem estrutura para estimar. DiaCaptura e o dia no Rio da
        // captura, para a serie por dia do candidato.
        DateTimeOffset? EstimadaCandidato = null, DateTimeOffset? EstimadaVies = null,
        DateTimeOffset? EstimadaHibrido = null,
        double FracaoDistanciaComTabela = 0, DateOnly DiaCaptura = default);

    // Ultima observacao do veiculo no fluxo de identidade, so para classificar
    // a expiracao. Mapa separado do de identidade para a regua desligada nao
    // guardar nada alem do que ja guardava.
    private sealed class EstadoRegua
    {
        public DateTimeOffset UltimaObservacaoEm;
        public Guid? SentidoId;
        public DateTimeOffset? SemSentidoDesde;
        public DateTimeOffset? UltimaPerdaInicioEm;
        public DateTimeOffset? UltimaPerdaFimEm;
    }

    private enum CausaExpiracao { Identidade, Sentido, Terminal, FimServico, Desconhecida }

    private sealed class Acumulador
    {
        public long Capturadas, SemPrevisao, Fechadas, SemDesfecho;
        public double SomaErro, SomaAbs, SomaQuadrados;
        public long Acerto1, Acerto2, Acerto5, DentroIntervalo;
        public long Saltos3, Saltos5, ComparacoesSalto;
        public long SemSentido, PerdasIdentidade;
        public double SegundosInvisivel;
        public long ExpiradasIdentidade, ExpiradasSentido, ExpiradasTerminal;
        public long ExpiradasFimServico, ExpiradasDesconhecida;
        public readonly long[] HistogramaPerda = EtaShadowRegua.HistogramaVazio();
        public readonly long[] Histograma = new long[EtaShadowSeriePonto.BordasHistograma.Length + 1];
    }

    private readonly object _gate = new();
    private readonly Dictionary<(string, string, string, string, string), Acumulador> _celulas = new();
    private readonly Dictionary<(DateTimeOffset, string, string), Acumulador> _serie = new();
    private readonly List<Pendente> _pendentes = [];
    private readonly Dictionary<(string, Guid), DateTimeOffset> _ultimaCaptura = new();
    private readonly Dictionary<(string, Guid), DateTimeOffset> _ultimaEstimativa = new();
    private readonly Dictionary<string, (bool ComSentido, DateTimeOffset Desde, DateTimeOffset UltimaObservacaoEm)> _identidade = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, EstadoRegua> _regua = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(DateOnly, string, string, string), AcumuladorDia> _candidatoDia = new();
    private readonly Dictionary<(DateOnly, string, string, string, string), AcumuladorPareado> _pareado = new();

    private sealed class AcumuladorPareado
    {
        public long Capturadas, Comparacoes, SemDesfecho;
        public double SomaErroAtual, SomaAbsAtual, SomaErroCandidato, SomaAbsCandidato;
        public double SomaErroHibrido, SomaAbsHibrido;
        public long Acerto2Atual, Acerto5Atual, VitoriasAtual;
        public long Acerto2Candidato, Acerto5Candidato, VitoriasCandidato;
        public long Acerto2Hibrido, Acerto5Hibrido, VitoriasHibrido;
    }

    private AcumuladorPareado Pareado(DateOnly dia, string linha, string horizonte,
        string tipoDia, string faixa)
    {
        var chave = (dia, linha, horizonte, tipoDia, faixa);
        if (!_pareado.TryGetValue(chave, out var acumulador))
            _pareado[chave] = acumulador = new AcumuladorPareado();
        return acumulador;
    }

    private sealed class AcumuladorDia
    {
        public long Capturadas, Fechadas, SemDesfecho, Acerto2, Acerto5;
        public long ComTabela, Fallback;
        public double SomaErro, SomaAbs;
    }
    private long _descartesOverflow;
    private long _identidadeOverflow, _reguaOverflow, _identidadeExpirados, _reguaExpirados;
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
                _paradasUltimoCicloColeta, _ultimoCicloColetaEm,
                _identidadeOverflow, _reguaOverflow, _identidadeExpirados,
                _reguaExpirados, _regua.Count);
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

    private Acumulador Celula(string linha, string horizonte, string tipoDia, string faixa,
        string metodo = "atual")
    {
        var chave = (metodo, linha, horizonte, tipoDia, faixa);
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

    // Dia no horario do Rio, para a serie por dia do candidato.
    internal static DateOnly DiaRioDe(DateTimeOffset instante)
    {
        var rio = TimeZoneInfo.ConvertTime(instante,
            TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"));
        return DateOnly.FromDateTime(rio.DateTime);
    }

    private AcumuladorDia Dia(DateOnly dia, string metodo, string linha, string horizonte)
    {
        var chave = (dia, metodo, linha, horizonte);
        if (!_candidatoDia.TryGetValue(chave, out var acumulador))
            _candidatoDia[chave] = acumulador = new AcumuladorDia();
        return acumulador;
    }

    // Pontua uma estimativa em sombra (candidato ou vies) na celula do
    // metodo e na serie por dia, no mesmo fechamento da previsao atual.
    private void FecharSombra(Pendente pendente, string metodo, DateTimeOffset estimada,
        DateTimeOffset cruzamento)
    {
        var erro = (cruzamento - estimada).TotalSeconds;
        var celula = Celula(pendente.CodigoLinha, pendente.Horizonte,
            pendente.TipoDia, pendente.Faixa, metodo);
        celula.Fechadas++;
        celula.SomaErro += erro;
        celula.SomaAbs += Math.Abs(erro);
        celula.SomaQuadrados += erro * erro;
        if (Math.Abs(erro) <= 60) celula.Acerto1++;
        if (Math.Abs(erro) <= 120) celula.Acerto2++;
        if (Math.Abs(erro) <= 300) celula.Acerto5++;
        var dia = Dia(pendente.DiaCaptura, metodo, pendente.CodigoLinha, pendente.Horizonte);
        dia.Fechadas++;
        dia.SomaErro += erro;
        dia.SomaAbs += Math.Abs(erro);
        if (Math.Abs(erro) <= 120) dia.Acerto2++;
        if (Math.Abs(erro) <= 300) dia.Acerto5++;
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
                // Candidato em sombra sobre a mesma previsao, so nas linhas
                // piloto. Nao muda amostragem nem o numero exibido; sem
                // estrutura carregada, a previsao segue sem candidato.
                DateTimeOffset? estimadaCandidato = null;
                DateTimeOffset? estimadaVies = null;
                DateTimeOffset? estimadaHibrido = null;
                var fracaoComTabela = 0.0;
                var diaCaptura = default(DateOnly);
                if (options.CandidatoTrechos && trechos is not null
                    && options.LinhasAmostradas.Contains(evento.CodigoLinha,
                        StringComparer.OrdinalIgnoreCase)
                    && trechos.Estimar(evento, agora, tipoDia, faixa) is { } candidato)
                {
                    estimadaCandidato = candidato.EstimadaPara;
                    fracaoComTabela = candidato.FracaoDistanciaComTabela;
                    diaCaptura = DiaRioDe(agora);
                    Celula(evento.CodigoLinha, horizonte, tipoDia, faixa,
                        "candidato_trechos").Capturadas++;
                    var diaCandidato = Dia(diaCaptura, "candidato_trechos",
                        evento.CodigoLinha, horizonte);
                    diaCandidato.Capturadas++;
                    // ComTabela: maioria da distancia precificada pela
                    // tabela; o resto e fallback de velocidade padrao.
                    if (fracaoComTabela >= 0.5) diaCandidato.ComTabela++;
                    else diaCandidato.Fallback++;
                    // A linha "atual" da serie por dia so conta previsao que
                    // tambem teve candidato: comparacao nas mesmas previsoes.
                    Dia(diaCaptura, "atual", evento.CodigoLinha, horizonte).Capturadas++;
                    if (options.ComparacaoPareada
                        && TrechosEtaService.EstimarHibrido(evento, candidato, agora)
                            is { } hibrido)
                    {
                        estimadaHibrido = hibrido;
                        Celula(evento.CodigoLinha, horizonte, tipoDia, faixa,
                            "hibrido").Capturadas++;
                        Pareado(diaCaptura, evento.CodigoLinha, horizonte,
                            tipoDia, faixa).Capturadas++;
                    }
                    if (horizonteMin >= options.ViesHorizonteMinimoMinutos)
                    {
                        estimadaVies = agora.AddSeconds(
                            (estimada - agora).TotalSeconds
                            * options.ViesFatorHorizonteLongo);
                        Celula(evento.CodigoLinha, horizonte, tipoDia, faixa,
                            "vies_longe").Capturadas++;
                        Dia(diaCaptura, "vies_longe", evento.CodigoLinha,
                            horizonte).Capturadas++;
                    }
                }
                if (_pendentes.Count >= options.MaxPendentes)
                {
                    Interlocked.Increment(ref _descartesOverflow);
                    continue;
                }
                _pendentes.Add(new Pendente(veiculo, evento.OcorrenciaParadaPadraoId,
                    evento.CodigoLinha, horizonte, tipoDia, faixa, agora, estimada,
                    options.ReguaHonesta ? evento.SentidoId : Guid.Empty,
                    options.ReguaHonesta
                        && evento.StationRole == PapeisEstacaoEvento.Destination,
                    estimadaCandidato, estimadaVies, estimadaHibrido,
                    fracaoComTabela, diaCaptura));
            }
        }
    }

    // Fecha pendentes com o cruzamento observado que ja nasce no pipeline.
    // O cruzamento e interpolado, entao o erro carrega a marca de dentro ou
    // fora do intervalo entre passagem interpolada e GPS da amostra.
    public void Fechar(IReadOnlyList<EventoViagem> eventos)
    {
        if (!options.Enabled) return;
        // Trecho so com a coleta viva: parado por teto, a captura de trecho
        // para junto; pendente ja capturado continua fechando e pontuando.
        if (Ativo) trechos?.ObservarPassagens(eventos);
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
                    if (pendente.EstimadaCandidato is { } estimadaCandidato)
                    {
                        FecharSombra(pendente, "candidato_trechos",
                            estimadaCandidato, cruzamento);
                        var diaAtual = Dia(pendente.DiaCaptura, "atual",
                            pendente.CodigoLinha, pendente.Horizonte);
                        diaAtual.Fechadas++;
                        diaAtual.SomaErro += erro;
                        diaAtual.SomaAbs += Math.Abs(erro);
                        if (Math.Abs(erro) <= 120) diaAtual.Acerto2++;
                        if (Math.Abs(erro) <= 300) diaAtual.Acerto5++;
                    }
                    if (pendente.EstimadaVies is { } estimadaVies)
                        FecharSombra(pendente, "vies_longe", estimadaVies, cruzamento);
                    if (pendente.EstimadaCandidato is { } candPareado
                        && pendente.EstimadaHibrido is { } hibPareado)
                    {
                        FecharSombra(pendente, "hibrido", hibPareado, cruzamento);
                        var erroCandidato = (cruzamento - candPareado).TotalSeconds;
                        var erroHibrido = (cruzamento - hibPareado).TotalSeconds;
                        var pareado = Pareado(pendente.DiaCaptura, pendente.CodigoLinha,
                            pendente.Horizonte, pendente.TipoDia, pendente.Faixa);
                        pareado.Comparacoes++;
                        pareado.SomaErroAtual += erro;
                        pareado.SomaAbsAtual += Math.Abs(erro);
                        pareado.SomaErroCandidato += erroCandidato;
                        pareado.SomaAbsCandidato += Math.Abs(erroCandidato);
                        pareado.SomaErroHibrido += erroHibrido;
                        pareado.SomaAbsHibrido += Math.Abs(erroHibrido);
                        if (Math.Abs(erro) <= 120) pareado.Acerto2Atual++;
                        if (Math.Abs(erro) <= 300) pareado.Acerto5Atual++;
                        if (Math.Abs(erroCandidato) <= 120) pareado.Acerto2Candidato++;
                        if (Math.Abs(erroCandidato) <= 300) pareado.Acerto5Candidato++;
                        if (Math.Abs(erroHibrido) <= 120) pareado.Acerto2Hibrido++;
                        if (Math.Abs(erroHibrido) <= 300) pareado.Acerto5Hibrido++;
                        var menor = Math.Min(Math.Abs(erro),
                            Math.Min(Math.Abs(erroCandidato), Math.Abs(erroHibrido)));
                        var vencedores = (Math.Abs(erro) == menor ? 1 : 0)
                            + (Math.Abs(erroCandidato) == menor ? 1 : 0)
                            + (Math.Abs(erroHibrido) == menor ? 1 : 0);
                        if (vencedores == 1)
                        {
                            if (Math.Abs(erro) == menor) pareado.VitoriasAtual++;
                            else if (Math.Abs(erroCandidato) == menor) pareado.VitoriasCandidato++;
                            else pareado.VitoriasHibrido++;
                        }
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
                var celula = Celula(pendente.CodigoLinha, pendente.Horizonte,
                    pendente.TipoDia, pendente.Faixa);
                celula.SemDesfecho++;
                var serie = Serie(agora, pendente.CodigoLinha, pendente.Horizonte);
                serie.SemDesfecho++;
                if (options.ReguaHonesta)
                {
                    // Causa observada na janela da previsao, nao prova: e o
                    // sinal que o fluxo de identidade ja tinha do veiculo.
                    switch (ClassificarExpiracao(pendente, agora))
                    {
                        case CausaExpiracao.Identidade:
                            celula.ExpiradasIdentidade++; serie.ExpiradasIdentidade++; break;
                        case CausaExpiracao.Sentido:
                            celula.ExpiradasSentido++; serie.ExpiradasSentido++; break;
                        case CausaExpiracao.Terminal:
                            celula.ExpiradasTerminal++; serie.ExpiradasTerminal++; break;
                        case CausaExpiracao.FimServico:
                            celula.ExpiradasFimServico++; serie.ExpiradasFimServico++; break;
                        default:
                            celula.ExpiradasDesconhecida++; serie.ExpiradasDesconhecida++; break;
                    }
                }
                if (pendente.EstimadaCandidato is not null)
                {
                    Celula(pendente.CodigoLinha, pendente.Horizonte, pendente.TipoDia,
                        pendente.Faixa, "candidato_trechos").SemDesfecho++;
                    Dia(pendente.DiaCaptura, "candidato_trechos", pendente.CodigoLinha,
                        pendente.Horizonte).SemDesfecho++;
                    Dia(pendente.DiaCaptura, "atual", pendente.CodigoLinha,
                        pendente.Horizonte).SemDesfecho++;
                }
                if (pendente.EstimadaHibrido is not null)
                {
                    Celula(pendente.CodigoLinha, pendente.Horizonte, pendente.TipoDia,
                        pendente.Faixa, "hibrido").SemDesfecho++;
                    Pareado(pendente.DiaCaptura, pendente.CodigoLinha,
                        pendente.Horizonte, pendente.TipoDia,
                        pendente.Faixa).SemDesfecho++;
                }
                if (pendente.EstimadaVies is not null)
                {
                    Celula(pendente.CodigoLinha, pendente.Horizonte, pendente.TipoDia,
                        pendente.Faixa, "vies_longe").SemDesfecho++;
                    Dia(pendente.DiaCaptura, "vies_longe", pendente.CodigoLinha,
                        pendente.Horizonte).SemDesfecho++;
                }
                _semDesfechoProcesso++;
                _ultimaExpiracaoEm = agora;
                expiradas++;
            }
            return expiradas;
        }
    }

    // Prioridade da classificacao: invisivel na janela ganha de troca de
    // sentido, que ganha de sumir antes do horario previsto (fim de servico
    // ou perda de sinal, indistinguiveis aqui), que ganha de parada destino
    // com o veiculo ainda ativo no mesmo sentido. Sem registro do veiculo no
    // fluxo de identidade, ou ativo no mesmo sentido em parada intermediaria
    // sem cruzamento, e desconhecida: atraso alem da janela, passagem nao
    // gerada ou casamento falho caem ai, sem fingir causa.
    private CausaExpiracao ClassificarExpiracao(Pendente pendente, DateTimeOffset agora)
    {
        if (!_regua.TryGetValue(pendente.Veiculo, out var estado))
            return CausaExpiracao.Desconhecida;
        if (estado.SemSentidoDesde is { } desde && desde <= agora)
            return CausaExpiracao.Identidade;
        if (estado.UltimaPerdaInicioEm is { } inicio
            && estado.UltimaPerdaFimEm is { } fim
            && inicio <= pendente.EstimadaPara && fim >= pendente.EstimadaPara)
            return CausaExpiracao.Identidade;
        if (estado.UltimaObservacaoEm > pendente.CapturadaEm
            && estado.SentidoId is { } sentido
            && pendente.SentidoId != Guid.Empty && sentido != pendente.SentidoId)
            return CausaExpiracao.Sentido;
        if (estado.UltimaObservacaoEm < pendente.EstimadaPara)
            return CausaExpiracao.FimServico;
        if (pendente.ParadaDestino)
            return CausaExpiracao.Terminal;
        return CausaExpiracao.Desconhecida;
    }

    // Alimenta o mapa da regua com a mesma posicao enriquecida que o contador
    // de identidade ja recebe; nenhuma fonte nova, nenhuma amostragem nova.
    // Mesmo teto de veiculos do mapa de identidade: fora do teto, a expiracao
    // classifica como desconhecida em vez de crescer sem limite.
    private void ObservarRegua(PosicaoVeiculoDto posicao, bool comSentido, DateTimeOffset agora)
    {
        if (!_regua.TryGetValue(posicao.Ordem, out var estado))
        {
            if (_regua.Count >= options.MaxVeiculosIdentidade) { _reguaOverflow++; return; }
            // Primeira vez visto ja sem sentido: o inicio real da perda e
            // desconhecido, marca agora e a duracao fica subestimada.
            _regua[posicao.Ordem] = new EstadoRegua
            {
                UltimaObservacaoEm = agora,
                SentidoId = comSentido ? posicao.SentidoId : null,
                SemSentidoDesde = comSentido ? null : agora,
            };
            return;
        }
        if (estado.SemSentidoDesde is { } desde && comSentido)
        {
            estado.UltimaPerdaInicioEm = desde;
            estado.UltimaPerdaFimEm = agora;
            estado.SemSentidoDesde = null;
        }
        else if (estado.SemSentidoDesde is null && !comSentido)
        {
            estado.SemSentidoDesde = agora;
        }
        estado.UltimaObservacaoEm = agora;
        estado.SentidoId = comSentido ? posicao.SentidoId : null;
    }

    // Contadores de identidade entre as APIs: veiculo que tinha sentido e
    // passa a atualizar sem sentido fica invisivel para o Radar.
    public void ObservarIdentidade(IReadOnlyList<PosicaoVeiculoDto> posicoes, DateTimeOffset agora)
    {
        if (!Ativo) return;
        lock (_gate)
        {
            var limiteMapa = agora.AddMinutes(-30);
            foreach (var chave in _identidade.Where(x => x.Value.UltimaObservacaoEm < limiteMapa)
                         .Select(x => x.Key).ToArray())
            { _identidade.Remove(chave); _identidadeExpirados++; }
            foreach (var chave in _regua.Where(x => x.Value.UltimaObservacaoEm < limiteMapa)
                         .Select(x => x.Key).ToArray())
            { _regua.Remove(chave); _reguaExpirados++; }
            var (tipoDia, faixa) = PeriodoDe(agora);
            if (posicoes.Count > 0) _ultimaObservacaoIdentidadeEm = agora;
            foreach (var posicao in posicoes)
            {
                if (string.IsNullOrWhiteSpace(posicao.Ordem)) continue;
                var comSentido = posicao.SentidoId is { } sentido && sentido != Guid.Empty;
                if (options.ReguaHonesta) ObservarRegua(posicao, comSentido, agora);
                if (!_identidade.TryGetValue(posicao.Ordem, out var anterior))
                {
                    if (_identidade.Count >= options.MaxVeiculosIdentidade) { _identidadeOverflow++; continue; }
                    _identidade[posicao.Ordem] = (comSentido, agora, agora);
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
                    _identidade[posicao.Ordem] = (false, agora, agora);
                }
                else if (!anterior.ComSentido && comSentido)
                {
                    var duracao = Math.Max(0, (agora - anterior.Desde).TotalSeconds);
                    var celula = Celula(posicao.CodigoLinha ?? "", "identidade", tipoDia, faixa);
                    celula.SegundosInvisivel += duracao;
                    var serie = Serie(agora, posicao.CodigoLinha ?? "", "identidade");
                    serie.SegundosInvisivel += duracao;
                    if (options.ReguaHonesta)
                    {
                        // Mesma atribuicao de SegundosInvisivel: linha, faixa
                        // e hora da recuperacao.
                        var bin = EtaShadowRegua.BinPerdaIdentidade(duracao);
                        celula.HistogramaPerda[bin]++;
                        serie.HistogramaPerda[bin]++;
                    }
                    _identidade[posicao.Ordem] = (true, agora, agora);
                }
                else if (!comSentido)
                {
                    Celula(posicao.CodigoLinha ?? "", "identidade", tipoDia, faixa).SemSentido++;
                    Serie(agora, posicao.CodigoLinha ?? "", "identidade").SemSentido++;
                    _identidade[posicao.Ordem] = (false, anterior.Desde, agora);
                }
                else
                    _identidade[posicao.Ordem] = (true, anterior.Desde, agora);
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
                par.Value.PerdasIdentidade, par.Value.SegundosInvisivel,
                par.Value.ExpiradasIdentidade, par.Value.ExpiradasSentido,
                par.Value.ExpiradasTerminal, par.Value.ExpiradasFimServico,
                par.Value.ExpiradasDesconhecida,
                (long[])par.Value.HistogramaPerda.Clone())).ToArray();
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
                (long[])par.Value.Histograma.Clone(),
                par.Value.ExpiradasIdentidade, par.Value.ExpiradasSentido,
                par.Value.ExpiradasTerminal, par.Value.ExpiradasFimServico,
                par.Value.ExpiradasDesconhecida,
                (long[])par.Value.HistogramaPerda.Clone())).ToArray();
            _serie.Clear();
            return resultado;
        }
    }

    // Drena os deltas pareados para gravacao em lote.
    public IReadOnlyList<EtaPareadoPonto> DrenarPareado()
    {
        lock (_gate)
        {
            var resultado = _pareado.Select(par => new EtaPareadoPonto(
                par.Key.Item1, par.Key.Item2, par.Key.Item3, par.Key.Item4, par.Key.Item5,
                par.Value.Capturadas, par.Value.Comparacoes, par.Value.SemDesfecho,
                par.Value.SomaErroAtual, par.Value.SomaAbsAtual,
                par.Value.Acerto2Atual, par.Value.Acerto5Atual, par.Value.VitoriasAtual,
                par.Value.SomaErroCandidato, par.Value.SomaAbsCandidato,
                par.Value.Acerto2Candidato, par.Value.Acerto5Candidato,
                par.Value.VitoriasCandidato,
                par.Value.SomaErroHibrido, par.Value.SomaAbsHibrido,
                par.Value.Acerto2Hibrido, par.Value.Acerto5Hibrido,
                par.Value.VitoriasHibrido)).ToArray();
            _pareado.Clear();
            return resultado;
        }
    }

    // Drena os deltas da serie por dia do candidato para gravacao em lote.
    public IReadOnlyList<EtaCandidatoDiaPonto> DrenarCandidatoDia()
    {
        lock (_gate)
        {
            var resultado = _candidatoDia.Select(par => new EtaCandidatoDiaPonto(
                par.Key.Item1, par.Key.Item2, par.Key.Item3, par.Key.Item4,
                par.Value.Capturadas, par.Value.Fechadas, par.Value.SemDesfecho,
                par.Value.SomaErro, par.Value.SomaAbs, par.Value.Acerto2,
                par.Value.Acerto5, par.Value.ComTabela, par.Value.Fallback)).ToArray();
            _candidatoDia.Clear();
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
    int ParadasUltimoCicloColeta, DateTimeOffset? UltimoCicloColetaEm,
    long IdentidadeOverflow = 0, long ReguaOverflow = 0,
    long IdentidadeExpirados = 0, long ReguaExpirados = 0, int VeiculosRegua = 0);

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
    double? SegundosInvisivelMedioPorPerda,
    // Regua honesta: causas somam ExpiradasClassificadas, que pode ser menor
    // que SemDesfecho (expiradas anteriores a regua nao tem causa). Os
    // percentuais sao sobre as classificadas, nunca sobre o total historico.
    long ExpiradasClassificadas = 0, long ExpiradasIdentidade = 0,
    long ExpiradasSentido = 0, long ExpiradasTerminal = 0,
    long ExpiradasFimServico = 0, long ExpiradasDesconhecida = 0,
    double? ExpiradasIdentidadePercentual = null,
    double? ExpiradasSentidoPercentual = null,
    double? ExpiradasTerminalPercentual = null,
    double? ExpiradasFimServicoPercentual = null,
    double? ExpiradasDesconhecidaPercentual = null,
    long PerdasIdentidadeRecuperadas = 0,
    long[]? HistogramaPerdaIdentidade = null,
    double[]? BordasHistogramaPerdaIdentidadeSegundos = null)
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
        var expIdentidade = Soma(c => c.ExpiradasIdentidade);
        var expSentido = Soma(c => c.ExpiradasSentido);
        var expTerminal = Soma(c => c.ExpiradasTerminal);
        var expFimServico = Soma(c => c.ExpiradasFimServico);
        var expDesconhecida = Soma(c => c.ExpiradasDesconhecida);
        var classificadas = expIdentidade + expSentido + expTerminal
            + expFimServico + expDesconhecida;
        var histogramaPerda = EtaShadowRegua.HistogramaVazio();
        foreach (var celula in lista)
        {
            var parcial = EtaShadowRegua.Normalizar(celula.HistogramaPerdaIdentidade);
            for (var i = 0; i < histogramaPerda.Length; i++)
                histogramaPerda[i] += parcial[i];
        }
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
            perdas > 0 ? Math.Round(invisivel / perdas, 1) : null,
            classificadas, expIdentidade, expSentido, expTerminal,
            expFimServico, expDesconhecida,
            Percentual(expIdentidade, classificadas),
            Percentual(expSentido, classificadas),
            Percentual(expTerminal, classificadas),
            Percentual(expFimServico, classificadas),
            Percentual(expDesconhecida, classificadas),
            histogramaPerda.Sum(), histogramaPerda,
            EtaShadowRegua.BordasPerdaIdentidadeSegundos);
    }
}
