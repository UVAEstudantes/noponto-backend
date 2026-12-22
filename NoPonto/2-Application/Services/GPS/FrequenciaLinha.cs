namespace NoPonto.Application.GPS;

// Frequencia observada por padrao de linha, em sombra: agregado de
// passagens e intervalos entre veiculos consecutivos, por tipo de dia e
// hora do Rio. So observa as passagens confirmadas que ja nascem no
// pipeline (PassagemParada da viagem operacional); nao guarda GPS bruto,
// nao altera ETA exibido, Radar nem as fontes. A leitura publica serve a
// tela da linha; a coleta comeca ligada e pode ser desligada pela flag
// Frequencia:Enabled sem tocar em mais nada.
//
// Referencia da passagem: o cruzamento do meio do tracado
// (PosicaoLinha >= 0,5) uma vez por viagem/volta, so quando o cruzamento
// foi observado (passagem anterior da mesma viagem antes do meio). Meio
// do trajeto evita a distorcao do terminal e cada viagem conta uma vez,
// entao passagem aqui e viagem observada, nao parada ultrapassada.
//
// Orcamento para o servidor caseiro (4 GB): agregado desde o nascimento
// (contagem, soma e histograma de intervalos), sem trilha bruta; estado
// em memoria com teto proprio (viagens acompanhadas, ultimo cruzamento
// por padrao e deltas aguardando flush) e teto de disco conferido a cada
// flush pelo worker, que para a coleta sozinha se estourar.
public sealed class FrequenciaOptions
{
    // Ligada por padrao: a coleta e so agregado e o endpoint responde
    // "medindo" enquanto a amostra nao fecha. Desligar e Frequencia:Enabled=false.
    public bool Enabled { get; set; } = true;
    // Filtro opcional de linhas. Vazio coleta todas; com filtro, as linhas
    // sempre amostradas entram junto, como no shadow do ETA. O binder soma
    // o array do appsettings ao padrao da classe, entao deduplica.
    private string[] _linhasAmostradas = [];
    public string[] LinhasAmostradas
    {
        get => _linhasAmostradas;
        set => _linhasAmostradas = (value ?? [])
            .Where(linha => !string.IsNullOrWhiteSpace(linha))
            .Select(linha => linha.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
    private string[] _linhasSempreAmostradas = ["838", "855", "884"];
    public string[] LinhasSempreAmostradas
    {
        get => _linhasSempreAmostradas;
        set => _linhasSempreAmostradas = (value ?? [])
            .Where(linha => !string.IsNullOrWhiteSpace(linha))
            .Select(linha => linha.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Concat(["838", "855", "884"])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
    public int FlushSegundos { get; set; } = 60;
    public int OrcamentoMb { get; set; } = 100;
    // Intervalos minimos numa celula (tipo de dia x hora) para o intervalo
    // tipico sair de "medindo" e virar numero na leitura publica.
    public int MinAmostraIntervalos { get; set; } = 5;
    public int MaxViagensMemoria { get; set; } = 20000;
    public int MaxPadroesMemoria { get; set; } = 20000;
    public int MaxCelulasDeltaMemoria { get; set; } = 50000;
    public bool ConfiguracaoInvalida { get; set; }

    public bool Valid() =>
        FlushSegundos is >= 10 and <= 3600
        && OrcamentoMb is >= 1 and <= 4096
        && MinAmostraIntervalos is >= 1 and <= 1000
        && MaxViagensMemoria is >= 100 and <= 200000
        && MaxPadroesMemoria is >= 100 and <= 200000
        && MaxCelulasDeltaMemoria is >= 100 and <= 1000000
        && LinhasAmostradas is { Length: <= 1000 }
        && LinhasSempreAmostradas is { Length: <= 100 };

    public bool LinhaColetada(string codigoLinha) =>
        LinhasAmostradas.Length == 0
        || LinhasAmostradas.Contains(codigoLinha, StringComparer.OrdinalIgnoreCase)
        || LinhasSempreAmostradas.Contains(codigoLinha, StringComparer.OrdinalIgnoreCase);
}

// Celula agregada de frequencia: uma por padrao/tipo de dia/hora. O
// histograma de intervalos (segundos) da mediana e p25-p75 aproximados
// sem guardar intervalo individual. DataRio so vem no delta de gravacao,
// para contar dias observados distintos na celula.
public sealed record FrequenciaAgregado(
    string CodigoLinha, Guid SentidoId, Guid PadraoVersaoId,
    string TipoDia, int Hora,
    long Passagens, long Intervalos, double SomaIntervalosSegundos,
    long[] HistogramaIntervalos,
    int DiasObservados = 0, DateOnly? DataRio = null,
    DateTimeOffset? PrimeiraObservacaoEmUtc = null,
    DateTimeOffset? AtualizadoEmUtc = null)
{
    // Bordas em segundos (2, 4, 6, 8, 10, 12, 15, 20, 25, 30, 40, 50, 60,
    // 90 e 120 min); o ultimo bin e aberto, para linha rara de madrugada.
    public static readonly double[] BordasHistogramaSegundos =
        [120, 240, 360, 480, 600, 720, 900, 1200, 1500, 1800, 2400, 3000,
         3600, 5400, 7200];

    public static int BinDe(double intervaloSegundos)
    {
        for (var i = 0; i < BordasHistogramaSegundos.Length; i++)
            if (intervaloSegundos <= BordasHistogramaSegundos[i]) return i;
        return BordasHistogramaSegundos.Length;
    }

    public static long[] HistogramaVazio() =>
        new long[BordasHistogramaSegundos.Length + 1];

    public static long[] NormalizarHistograma(long[]? histograma)
    {
        var resultado = HistogramaVazio();
        if (histograma is null) return resultado;
        Array.Copy(histograma, resultado,
            Math.Min(histograma.Length, resultado.Length));
        return resultado;
    }

    // Percentil aproximado pelo histograma, interpolando dentro do bin.
    // No bin aberto devolve a borda inferior: "pelo menos isso", leitura
    // honesta em vez de numero inventado.
    public static double? PercentilSegundos(long[] histograma, double percentil)
    {
        var total = histograma.Sum();
        if (total == 0) return null;
        var alvo = Math.Clamp(percentil, 0, 1) * total;
        long acumulado = 0;
        for (var i = 0; i < histograma.Length; i++)
        {
            if (acumulado + histograma[i] < alvo)
            {
                acumulado += histograma[i];
                continue;
            }
            var inferior = i == 0 ? 0 : BordasHistogramaSegundos[i - 1];
            if (i >= BordasHistogramaSegundos.Length) return inferior;
            var fracao = histograma[i] > 0
                ? (alvo - acumulado) / histograma[i] : 0;
            return Math.Round(
                inferior + fracao * (BordasHistogramaSegundos[i] - inferior), 1);
        }
        return null;
    }
}

public sealed record FrequenciaEstado(
    bool Ativo, bool Habilitado, bool ConfiguracaoValida, bool ParadoPorTeto,
    int OrcamentoMb, int FlushSegundos, int MinAmostraIntervalos,
    string[] LinhasAmostradas, string[] LinhasSempreAmostradas,
    int ViagensAcompanhadas, int PadroesAcompanhados, int CelulasDelta,
    long EventosObservados, long Cruzamentos, long IntervalosRegistrados,
    long Descartados, long Duplicados, long DescartesOverflow,
    DateTimeOffset? UltimoCruzamentoEm, DateTimeOffset? UltimoFlushEm,
    long TotalFlushes, long UltimoTamanhoBytes,
    DateTimeOffset? UltimoErroFlushEm, string? UltimoErroFlushTipo);

public sealed class FrequenciaService(FrequenciaOptions options)
{
    // Cruzamento do meio do tracado, uma vez por viagem/volta.
    internal const double PosicaoReferencia = 0.5;
    // Intervalo fora dessa janela nao e frequencia: abaixo e ruido de
    // interpolacao ou duplicidade, acima e buraco de servico (fim da
    // operacao, perda longa de sinal) e nao pode virar "intervalo tipico".
    internal const double IntervaloMinimoSegundos = 10;
    internal const double IntervaloMaximoSegundos = 3 * 3600;
    private const int MaxEventosDedupe = 50000;

    private readonly record struct ChaveCelula(
        string CodigoLinha, Guid SentidoId, Guid PadraoVersaoId,
        string TipoDia, int Hora, DateOnly DataRio);

    private sealed class Acumulador
    {
        public long Passagens, Intervalos;
        public double SomaIntervalos;
        public readonly long[] Histograma = FrequenciaAgregado.HistogramaVazio();
    }

    private sealed class ViagemAcompanhada
    {
        public Guid PadraoVersaoId;
        public double UltimaPosicao;
        public bool CruzouReferencia;
        public DateTimeOffset UltimaPassagemEm;
    }

    private readonly object _gate = new();
    private readonly Dictionary<(Guid ViagemId, int Volta), ViagemAcompanhada>
        _viagens = new();
    private readonly Dictionary<Guid, DateTimeOffset> _ultimoCruzamentoPorPadrao = new();
    private readonly Dictionary<ChaveCelula, Acumulador> _deltas = new();
    private readonly HashSet<string> _eventosVistos = new(StringComparer.Ordinal);
    private volatile bool _paradoPorTeto;
    private long _eventos, _cruzamentos, _intervalos, _descartados;
    private long _duplicados, _descartesOverflow;
    private DateTimeOffset? _ultimoCruzamentoEm, _ultimoFlushEm, _ultimoErroFlushEm;
    private long _totalFlushes, _ultimoTamanhoBytes;
    private string? _ultimoErroFlushTipo;

    public FrequenciaOptions Options => options;
    public bool Ativo => options.Enabled && options.Valid() && !_paradoPorTeto;
    public bool ParadoPorTeto => _paradoPorTeto;

    // Tipo de dia, hora e data no horario do Rio, mesma regua do shadow.
    internal static (string TipoDia, int Hora, DateOnly Data) PeriodoDe(
        DateTimeOffset instante)
    {
        var rio = TimeZoneInfo.ConvertTime(instante,
            TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"));
        var tipo = rio.DayOfWeek switch
        {
            DayOfWeek.Saturday => "sabado",
            DayOfWeek.Sunday => "domingo",
            _ => "util"
        };
        return (tipo, rio.Hour, DateOnly.FromDateTime(rio.DateTime));
    }

    // Passagens confirmadas do outbox de viagens, ja persistidas. Chamado
    // fora do caminho quente do polling, no mesmo ponto em que o shadow do
    // ETA fecha previsoes; falha aqui nunca derruba o outbox.
    public void ObservarPassagens(IReadOnlyList<EventoViagem> eventos)
    {
        if (!Ativo) return;
        lock (_gate)
        {
            foreach (var evento in eventos)
            {
                if (evento.Tipo != "PassagemParada"
                    || evento.TimestampPassagem is not { } cruzamentoParada
                    || evento.PosicaoLinha is not { } posicao
                    || !double.IsFinite(posicao) || posicao is < 0 or > 1
                    || evento.PadraoVersaoId == Guid.Empty
                    || evento.SentidoId == Guid.Empty
                    || string.IsNullOrWhiteSpace(evento.CodigoLinha))
                    continue;
                _eventos++;
                // Reprocesso do outbox (retry depois do fechamento) nao
                // conta a mesma passagem duas vezes.
                if (!string.IsNullOrEmpty(evento.EventId)
                    && !_eventosVistos.Add(evento.EventId))
                {
                    _duplicados++;
                    continue;
                }
                if (_eventosVistos.Count > MaxEventosDedupe)
                    _eventosVistos.Clear();
                if (!options.LinhaColetada(evento.CodigoLinha))
                {
                    _descartados++;
                    continue;
                }
                Observar(evento, posicao, cruzamentoParada);
            }
        }
    }

    private void Observar(EventoViagem evento, double posicao,
        DateTimeOffset cruzamentoParada)
    {
        var chaveViagem = (evento.ViagemId, evento.Volta ?? 0);
        if (!_viagens.TryGetValue(chaveViagem, out var viagem))
        {
            if (_viagens.Count >= options.MaxViagensMemoria)
                PodarViagens(cruzamentoParada);
            if (_viagens.Count >= options.MaxViagensMemoria)
            {
                _descartesOverflow++;
                return;
            }
            viagem = new ViagemAcompanhada
            {
                PadraoVersaoId = evento.PadraoVersaoId,
                UltimaPosicao = posicao,
                // Viagem que aparece depois do meio nao teve cruzamento
                // observado: nao inventa passagem com horario atrasado.
                CruzouReferencia = posicao >= PosicaoReferencia,
                UltimaPassagemEm = cruzamentoParada
            };
            _viagens[chaveViagem] = viagem;
            return;
        }
        if (viagem.PadraoVersaoId != evento.PadraoVersaoId)
        {
            // Troca de padrao no meio da viagem: recomeca o acompanhamento
            // no padrao novo, sem cruzar referencia com posicao do antigo.
            viagem.PadraoVersaoId = evento.PadraoVersaoId;
            viagem.UltimaPosicao = posicao;
            viagem.CruzouReferencia = posicao >= PosicaoReferencia;
            viagem.UltimaPassagemEm = cruzamentoParada;
            return;
        }
        var cruzouAgora = !viagem.CruzouReferencia
            && viagem.UltimaPosicao < PosicaoReferencia
            && posicao >= PosicaoReferencia;
        if (cruzamentoParada >= viagem.UltimaPassagemEm)
        {
            viagem.UltimaPosicao = posicao;
            viagem.UltimaPassagemEm = cruzamentoParada;
        }
        if (!cruzouAgora) return;
        viagem.CruzouReferencia = true;
        RegistrarCruzamento(evento, cruzamentoParada);
    }

    private void RegistrarCruzamento(EventoViagem evento, DateTimeOffset cruzamento)
    {
        _cruzamentos++;
        if (_ultimoCruzamentoEm is null || cruzamento > _ultimoCruzamentoEm)
            _ultimoCruzamentoEm = cruzamento;
        var (tipoDia, hora, data) = PeriodoDe(cruzamento);
        var celula = CelulaDelta(evento, tipoDia, hora, data);
        if (celula is not null) celula.Passagens++;

        if (_ultimoCruzamentoPorPadrao.TryGetValue(evento.PadraoVersaoId,
                out var anterior))
        {
            var intervalo = (cruzamento - anterior).TotalSeconds;
            if (intervalo is >= IntervaloMinimoSegundos
                    and <= IntervaloMaximoSegundos)
            {
                if (celula is not null)
                {
                    celula.Intervalos++;
                    celula.SomaIntervalos += intervalo;
                    celula.Histograma[FrequenciaAgregado.BinDe(intervalo)]++;
                }
                _intervalos++;
            }
            else
            {
                // Fora de ordem, ruido ou buraco de servico: a passagem
                // conta, o intervalo nao.
                _descartados++;
            }
            if (cruzamento <= anterior) return;
        }
        else if (_ultimoCruzamentoPorPadrao.Count >= options.MaxPadroesMemoria)
        {
            _descartesOverflow++;
            return;
        }
        _ultimoCruzamentoPorPadrao[evento.PadraoVersaoId] = cruzamento;
    }

    private Acumulador? CelulaDelta(EventoViagem evento, string tipoDia,
        int hora, DateOnly data)
    {
        var chave = new ChaveCelula(evento.CodigoLinha.Trim(), evento.SentidoId,
            evento.PadraoVersaoId, tipoDia, hora, data);
        if (_deltas.TryGetValue(chave, out var acumulador)) return acumulador;
        if (_deltas.Count >= options.MaxCelulasDeltaMemoria)
        {
            _descartesOverflow++;
            return null;
        }
        return _deltas[chave] = new Acumulador();
    }

    // Viagem sem passagem ha mais de 3h nao cruza mais referencia util.
    private void PodarViagens(DateTimeOffset agora)
    {
        var limite = agora.AddHours(-3);
        List<(Guid, int)>? remover = null;
        foreach (var (chave, viagem) in _viagens)
            if (viagem.UltimaPassagemEm < limite)
                (remover ??= []).Add(chave);
        if (remover is null) return;
        foreach (var chave in remover) _viagens.Remove(chave);
    }

    // Drena os deltas para gravacao em lote no flush do worker.
    public IReadOnlyList<FrequenciaAgregado> DrenarDeltas()
    {
        lock (_gate)
        {
            var resultado = _deltas.Select(par => new FrequenciaAgregado(
                par.Key.CodigoLinha, par.Key.SentidoId, par.Key.PadraoVersaoId,
                par.Key.TipoDia, par.Key.Hora,
                par.Value.Passagens, par.Value.Intervalos,
                par.Value.SomaIntervalos,
                (long[])par.Value.Histograma.Clone(),
                DataRio: par.Key.DataRio)).ToArray();
            _deltas.Clear();
            return resultado;
        }
    }

    public void RegistrarFlush(DateTimeOffset agora, long tamanhoBytes)
    {
        lock (_gate)
        {
            _ultimoFlushEm = agora;
            _totalFlushes++;
            _ultimoTamanhoBytes = tamanhoBytes;
        }
    }

    public void RegistrarErroFlush(DateTimeOffset agora, string tipo)
    {
        lock (_gate)
        {
            _ultimoErroFlushEm = agora;
            _ultimoErroFlushTipo = tipo;
        }
    }

    public void PararPorTeto() => _paradoPorTeto = true;

    public FrequenciaEstado Estado()
    {
        lock (_gate)
            return new FrequenciaEstado(
                Ativo, options.Enabled,
                options.Valid() && !options.ConfiguracaoInvalida,
                _paradoPorTeto, options.OrcamentoMb, options.FlushSegundos,
                options.MinAmostraIntervalos,
                options.LinhasAmostradas, options.LinhasSempreAmostradas,
                _viagens.Count, _ultimoCruzamentoPorPadrao.Count, _deltas.Count,
                _eventos, _cruzamentos, _intervalos, _descartados,
                _duplicados, _descartesOverflow,
                _ultimoCruzamentoEm, _ultimoFlushEm, _totalFlushes,
                _ultimoTamanhoBytes, _ultimoErroFlushEm, _ultimoErroFlushTipo);
    }
}
