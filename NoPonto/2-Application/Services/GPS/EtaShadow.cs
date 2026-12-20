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
    // Maior massa historica mais 838, 855 e 884, de uso frequente.
    public string[] LinhasAmostradas { get; set; } =
        ["621", "862", "371", "622", "852", "866", "863", "SP805", "652", "872",
         "838", "855", "884"];
    public int AmostraOutrasLinhasPercentual { get; set; } = 10;
    public int MaxPendentes { get; set; } = 2000;
    public int MaxVeiculosIdentidade { get; set; } = 5000;
    public int HorizonteMaximoMinutos { get; set; } = 60;
    public int ExpiracaoAposEstimativaMinutos { get; set; } = 10;
    public int IntervaloCapturaSegundos { get; set; } = 60;
    public int OrcamentoMb { get; set; } = 250;
    public int FlushSegundos { get; set; } = 60;

    public bool Valid() =>
        AmostraOutrasLinhasPercentual is >= 0 and <= 100
        && MaxPendentes is >= 10 and <= 20000
        && MaxVeiculosIdentidade is >= 100 and <= 50000
        && HorizonteMaximoMinutos is >= 5 and <= 240
        && ExpiracaoAposEstimativaMinutos is >= 1 and <= 120
        && IntervaloCapturaSegundos is >= 5 and <= 3600
        && OrcamentoMb is >= 1 and <= 4096
        && FlushSegundos is >= 10 and <= 3600
        && LinhasAmostradas is { Length: <= 100 };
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
    }

    private readonly object _gate = new();
    private readonly Dictionary<(string, string, string, string, string), Acumulador> _celulas = new();
    private readonly List<Pendente> _pendentes = [];
    private readonly Dictionary<(string, Guid), DateTimeOffset> _ultimaCaptura = new();
    private readonly Dictionary<(string, Guid), DateTimeOffset> _ultimaEstimativa = new();
    private readonly Dictionary<string, (bool ComSentido, DateTimeOffset Desde)> _identidade = new(StringComparer.OrdinalIgnoreCase);
    private long _descartesOverflow;
    private volatile bool _paradoPorTeto;

    public bool Ativo => options.Enabled && options.Valid() && !_paradoPorTeto;
    public bool ParadoPorTeto => _paradoPorTeto;
    public long DescartesOverflow => Interlocked.Read(ref _descartesOverflow);
    public int Pendentes { get { lock (_gate) return _pendentes.Count; } }
    public EtaShadowOptions Options => options;

    public void PararPorTeto() => _paradoPorTeto = true;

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
                    continue;
                }
                var horizonteMin = (estimada - agora).TotalMinutes;
                if (horizonteMin < 0 || horizonteMin > options.HorizonteMaximoMinutos) continue;
                var horizonte = HorizonteDe(horizonteMin);
                var celula = Celula(evento.CodigoLinha, horizonte, tipoDia, faixa);
                celula.Capturadas++;
                if (_ultimaEstimativa.TryGetValue(chaveCaptura, out var anterior))
                {
                    var salto = Math.Abs((estimada - anterior).TotalMinutes);
                    celula.ComparacoesSalto++;
                    if (salto > 3) celula.Saltos3++;
                    if (salto > 5) celula.Saltos5++;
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
                    celula.SomaErro += erro;
                    celula.SomaAbs += Math.Abs(erro);
                    celula.SomaQuadrados += erro * erro;
                    if (Math.Abs(erro) <= 60) celula.Acerto1++;
                    if (Math.Abs(erro) <= 120) celula.Acerto2++;
                    if (Math.Abs(erro) <= 300) celula.Acerto5++;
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
                    _identidade[posicao.Ordem] = (false, agora);
                }
                else if (!anterior.ComSentido && comSentido)
                {
                    var celula = Celula(posicao.CodigoLinha ?? "", "identidade", tipoDia, faixa);
                    celula.SegundosInvisivel += Math.Max(0, (agora - anterior.Desde).TotalSeconds);
                    _identidade[posicao.Ordem] = (true, agora);
                }
                else if (!comSentido)
                {
                    Celula(posicao.CodigoLinha ?? "", "identidade", tipoDia, faixa).SemSentido++;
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
}
