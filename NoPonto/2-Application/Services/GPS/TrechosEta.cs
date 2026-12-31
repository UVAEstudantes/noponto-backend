using NoPonto.Application.EventosParada;

namespace NoPonto.Application.GPS;

// Tabela de tempo de trecho entre paradas consecutivas e candidato de ETA
// em sombra sobre ela. So observa: nao altera ETA exibido, Radar nem a
// coleta atual do shadow. Tudo atras de flag desligada por padrao
// (EtaShadow:CapturaTrechos e EtaShadow:CandidatoTrechos).
//
// Orcamento para o servidor caseiro (4 GB): so as linhas piloto do shadow,
// agregado desde o nascimento (soma/contagem, sem trilha bruta), teto de
// entradas em memoria e o mesmo teto de disco do shadow (OrcamentoMb,
// 250 MB por padrao) somando as tabelas novas; no teto a captura para
// sozinha junto com o shadow. Nenhuma consulta propria no caminho quente:
// a estrutura das linhas piloto e a tabela gravada sao carregadas pelo
// worker do shadow, em lote, fora da resposta ao app.
public sealed record TrechoAgregado(
    string CodigoLinha, Guid SentidoId, Guid PadraoVersaoId,
    Guid OcorrenciaOrigemId, Guid OcorrenciaDestinoId,
    string TipoDia, string Faixa,
    long Contagem, double SomaSegundos, double SomaQuadradosSegundos)
{
    public double? TempoMedioSegundos => Contagem > 0 ? SomaSegundos / Contagem : null;
}

public sealed record OcorrenciaEstruturaTrechos(
    Guid OcorrenciaId, int Ordem, double PosicaoTracado, double DistanciaAcumuladaMetros);

// Estrutura de uma versao de padrao das linhas piloto, ordenada ao longo do
// tracado, para o candidato somar os trechos restantes ate a parada alvo.
public sealed record EstruturaPadraoTrechos(
    Guid PadraoVersaoId, double ComprimentoMetros,
    IReadOnlyList<OcorrenciaEstruturaTrechos> Ocorrencias);

// Resultado da estimativa do candidato: horario estimado e quanto da
// distancia restante foi precificado pela tabela (o resto caiu na
// velocidade padrao). Fracao 0 e candidato igual a fallback puro.
public sealed record EstimativaCandidatoTrechos(
    DateTimeOffset EstimadaPara, double FracaoDistanciaComTabela,
    int Trechos, int TrechosComTabela,
    double DistanciaRestanteMetros = 0, double Segundos = 0);

// Agregado da comparacao pareada: mesma previsao, mesma chegada real, tres
// metodos. Uma linha por dia/linha/horizonte/faixa/tipo de dia; vitoria e
// menor erro absoluto na mesma previsao, empate nao conta para ninguem.
public sealed record EtaPareadoPonto(
    DateOnly Dia, string CodigoLinha, string Horizonte, string TipoDia, string Faixa,
    long Capturadas, long Comparacoes, long SemDesfecho,
    double SomaErroAtual, double SomaAbsAtual, long Acerto2Atual, long Acerto5Atual, long VitoriasAtual,
    double SomaErroCandidato, double SomaAbsCandidato, long Acerto2Candidato, long Acerto5Candidato, long VitoriasCandidato,
    double SomaErroHibrido, double SomaAbsHibrido, long Acerto2Hibrido, long Acerto5Hibrido, long VitoriasHibrido);

// Ponto da serie por dia (horario do Rio) da comparacao nas mesmas
// previsoes: metodo atual, candidato_trechos e vies_longe dividem a mesma
// tabela, um registro por dia/linha/horizonte/metodo.
public sealed record EtaCandidatoDiaPonto(
    DateOnly Dia, string Metodo, string CodigoLinha, string Horizonte,
    long Capturadas, long Fechadas, long SemDesfecho,
    double SomaErroSegundos, double SomaErroAbsolutoSegundos,
    long Acerto2Min, long Acerto5Min, long ComTabela, long Fallback);

public sealed record TrechosEtaEstado(
    bool CapturaHabilitada, bool CandidatoHabilitado,
    int TrechosEmMemoria, int MaxTrechosMemoria, int EstruturasEmMemoria,
    long TrechosObservadosProcesso, long TrechosDescartadosProcesso,
    long DescartesOverflow, long EstimativasCandidatoProcesso,
    long EstimativasSemEstruturaProcesso, DateTimeOffset? UltimaCargaEm);

public sealed class TrechosEtaService(EtaShadowOptions options)
{
    // Trecho fora dessa janela nao e tempo de viagem entre paradas
    // consecutivas: e parada longa em terminal, perda de sinal ou casamento
    // errado. Descartar protege a media desde o nascimento.
    internal const double TrechoMinimoSegundos = 5;
    internal const double TrechoMaximoSegundos = 1800;

    private readonly record struct ChaveTrecho(
        string CodigoLinha, Guid SentidoId, Guid PadraoVersaoId,
        Guid OrigemId, Guid DestinoId, string TipoDia, string Faixa);

    private sealed class AcumuladorTrecho
    {
        public long Contagem;
        public double Soma, SomaQuadrados;
    }

    private sealed record UltimaPassagem(
        string CodigoLinha, Guid SentidoId, Guid PadraoVersaoId,
        Guid OcorrenciaId, int Ordem, DateTimeOffset Cruzamento);

    private readonly object _gate = new();
    private readonly Dictionary<ChaveTrecho, AcumuladorTrecho> _tabela = new();
    private readonly Dictionary<ChaveTrecho, AcumuladorTrecho> _deltas = new();
    private readonly Dictionary<(Guid ViagemId, int Volta), UltimaPassagem> _ultimaPassagem = new();
    private Dictionary<Guid, EstruturaPadraoTrechos> _estrutura = new();
    private long _observados, _descartados, _descartesOverflow;
    private long _estimativas, _estimativasSemEstrutura;
    private DateTimeOffset? _ultimaCargaEm;

    public bool CapturaAtiva => options.Enabled && options.CapturaTrechos && options.Valid();
    public bool CandidatoAtivo => options.Enabled && options.CandidatoTrechos && options.Valid();

    public TrechosEtaEstado Estado()
    {
        lock (_gate)
            return new TrechosEtaEstado(
                options.CapturaTrechos, options.CandidatoTrechos,
                _tabela.Count, options.MaxTrechosMemoria, _estrutura.Count,
                _observados, _descartados, _descartesOverflow,
                _estimativas, _estimativasSemEstrutura, _ultimaCargaEm);
    }

    // Carga inicial da tabela gravada, feita pelo worker. Soma sobre o que
    // ja foi observado neste processo sem perder delta aguardando flush.
    public void CarregarTabela(IReadOnlyList<TrechoAgregado> agregados, DateTimeOffset agora)
    {
        lock (_gate)
        {
            foreach (var agregado in agregados)
            {
                var chave = new ChaveTrecho(agregado.CodigoLinha, agregado.SentidoId,
                    agregado.PadraoVersaoId, agregado.OcorrenciaOrigemId,
                    agregado.OcorrenciaDestinoId, agregado.TipoDia, agregado.Faixa);
                if (!_tabela.TryGetValue(chave, out var atual))
                {
                    if (_tabela.Count >= options.MaxTrechosMemoria) continue;
                    _tabela[chave] = atual = new AcumuladorTrecho();
                }
                atual.Contagem += agregado.Contagem;
                atual.Soma += agregado.SomaSegundos;
                atual.SomaQuadrados += agregado.SomaQuadradosSegundos;
            }
            _ultimaCargaEm = agora;
        }
    }

    public void CarregarEstrutura(IReadOnlyList<EstruturaPadraoTrechos> estruturas)
    {
        lock (_gate)
            _estrutura = estruturas
                .Where(e => e.ComprimentoMetros > 0 && e.Ocorrencias.Count > 0)
                .ToDictionary(e => e.PadraoVersaoId);
    }

    // Captura de trecho a partir das passagens que ja nascem no pipeline.
    // PassagemParada so e gerada para viagem operacional confirmada, entao
    // identidade herdada ou perdida nao gera trecho: sem cruzamento
    // confirmado nas duas paradas, nao ha par consecutivo para somar. As
    // guardas abaixo recusam o resto: outra viagem ou volta, ordem pulada,
    // troca de sentido/versao no meio e tempo fora da janela plausivel.
    public void ObservarPassagens(IReadOnlyList<EventoViagem> eventos)
    {
        if (!CapturaAtiva) return;
        lock (_gate)
        {
            foreach (var evento in eventos)
            {
                if (evento.Tipo != "PassagemParada"
                    || evento.OcorrenciaParadaPadraoId is not { } ocorrencia
                    || evento.Ordem is not { } ordem
                    || evento.TimestampPassagem is not { } cruzamento)
                    continue;
                if (!options.LinhasAmostradas.Contains(evento.CodigoLinha,
                        StringComparer.OrdinalIgnoreCase))
                    continue;
                var chaveViagem = (evento.ViagemId, evento.Volta ?? 0);
                if (!_ultimaPassagem.TryGetValue(chaveViagem, out var anterior))
                {
                    if (_ultimaPassagem.Count >= options.MaxVeiculosIdentidade)
                        _ultimaPassagem.Clear();
                    _ultimaPassagem[chaveViagem] = new UltimaPassagem(
                        evento.CodigoLinha, evento.SentidoId, evento.PadraoVersaoId,
                        ocorrencia, ordem, cruzamento);
                    continue;
                }
                var segundos = (cruzamento - anterior.Cruzamento).TotalSeconds;
                var consecutivo = ordem == anterior.Ordem + 1
                    && evento.SentidoId == anterior.SentidoId
                    && evento.PadraoVersaoId == anterior.PadraoVersaoId
                    && string.Equals(evento.CodigoLinha, anterior.CodigoLinha,
                        StringComparison.OrdinalIgnoreCase);
                if (consecutivo
                    && segundos is >= TrechoMinimoSegundos and <= TrechoMaximoSegundos)
                {
                    // Faixa e tipo de dia do inicio do trecho.
                    var (tipoDia, faixa) = EtaShadowService.PeriodoDe(anterior.Cruzamento);
                    var chave = new ChaveTrecho(evento.CodigoLinha, evento.SentidoId,
                        evento.PadraoVersaoId, anterior.OcorrenciaId, ocorrencia,
                        tipoDia, faixa);
                    Somar(_tabela, chave, segundos, contarOverflow: true);
                    Somar(_deltas, chave, segundos, contarOverflow: false);
                    _observados++;
                }
                else if (ordem > anterior.Ordem)
                {
                    // Par nao consecutivo ou tempo implausivel: nao entra na
                    // tabela, mas a passagem atual vira a referencia do
                    // proximo trecho.
                    _descartados++;
                }
                // Fora de ordem (cruzamento mais velho que o guardado) nao
                // regride a referencia da viagem.
                if (cruzamento >= anterior.Cruzamento)
                    _ultimaPassagem[chaveViagem] = new UltimaPassagem(
                        evento.CodigoLinha, evento.SentidoId, evento.PadraoVersaoId,
                        ocorrencia, ordem, cruzamento);
            }
        }
    }

    private void Somar(Dictionary<ChaveTrecho, AcumuladorTrecho> destino,
        ChaveTrecho chave, double segundos, bool contarOverflow)
    {
        if (!destino.TryGetValue(chave, out var acumulador))
        {
            if (destino.Count >= options.MaxTrechosMemoria)
            {
                if (contarOverflow) _descartesOverflow++;
                return;
            }
            destino[chave] = acumulador = new AcumuladorTrecho();
        }
        acumulador.Contagem++;
        acumulador.Soma += segundos;
        acumulador.SomaQuadrados += segundos * segundos;
    }

    // Candidato: soma o tempo medio de cada trecho restante ate a parada
    // alvo; trecho sem contagem minima cai na velocidade padrao sobre a
    // distancia do trecho (a mesma referencia de 20 km/h do ETA fisico).
    // O primeiro trecho e parcial: so a distancia do veiculo ate a proxima
    // parada, precificada pela velocidade media daquele trecho.
    public EstimativaCandidatoTrechos? Estimar(EventoParadaDto evento,
        DateTimeOffset agora, string tipoDia, string faixa)
    {
        if (!CandidatoAtivo) return null;
        if (evento.PosicaoNaRotaVeiculo is not { } progresso
            || !double.IsFinite(progresso))
            return null;
        lock (_gate)
        {
            if (!_estrutura.TryGetValue(evento.PadraoVersaoId, out var estrutura))
            {
                _estimativasSemEstrutura++;
                return null;
            }
            var ocorrencias = estrutura.Ocorrencias;
            var indiceAlvo = -1;
            for (var i = 0; i < ocorrencias.Count; i++)
                if (ocorrencias[i].OcorrenciaId == evento.OcorrenciaParadaPadraoId)
                { indiceAlvo = i; break; }
            if (indiceAlvo < 0 || ocorrencias[indiceAlvo].PosicaoTracado + 1e-7 < progresso)
            {
                _estimativasSemEstrutura++;
                return null;
            }
            var velocidadePadraoMs = options.TrechosVelocidadePadraoKmh / 3.6;
            double segundos = 0, distanciaTotal = 0, distanciaComTabela = 0;
            var trechos = 0;
            var trechosComTabela = 0;
            for (var i = indiceAlvo; i >= 0; i--)
            {
                var destino = ocorrencias[i];
                if (destino.PosicaoTracado + 1e-7 < progresso) break;
                var origem = i > 0 ? ocorrencias[i - 1] : null;
                var distanciaTrecho = origem is null
                    ? destino.DistanciaAcumuladaMetros
                    : destino.DistanciaAcumuladaMetros - origem.DistanciaAcumuladaMetros;
                if (distanciaTrecho <= 0)
                    distanciaTrecho = Math.Max(0,
                        (destino.PosicaoTracado - (origem?.PosicaoTracado ?? 0))
                        * estrutura.ComprimentoMetros);
                // Distancia que falta neste trecho: inteira, menos o que o
                // veiculo ja andou dentro dele.
                var restante = Math.Min(distanciaTrecho,
                    Math.Max(0, (destino.PosicaoTracado - progresso)
                        * estrutura.ComprimentoMetros));
                if (restante <= 0 && i != indiceAlvo) continue;
                trechos++;
                distanciaTotal += restante;
                double? tempoMedio = null;
                if (origem is not null
                    && _tabela.TryGetValue(new ChaveTrecho(evento.CodigoLinha,
                        evento.SentidoId, evento.PadraoVersaoId, origem.OcorrenciaId,
                        destino.OcorrenciaId, tipoDia, faixa), out var agregado)
                    && agregado.Contagem >= options.TrechosMinContagem
                    && agregado.Soma > 0)
                    tempoMedio = agregado.Soma / agregado.Contagem;
                if (tempoMedio is { } media && distanciaTrecho > 0)
                {
                    segundos += restante / (distanciaTrecho / media);
                    distanciaComTabela += restante;
                    trechosComTabela++;
                }
                else
                {
                    segundos += restante / velocidadePadraoMs;
                }
                if (origem is null || origem.PosicaoTracado + 1e-7 < progresso) break;
            }
            if (trechos == 0 || !double.IsFinite(segundos)) return null;
            _estimativas++;
            return new EstimativaCandidatoTrechos(
                agora.AddSeconds(segundos),
                distanciaTotal > 0 ? distanciaComTabela / distanciaTotal : 0,
                trechos, trechosComTabela, distanciaTotal, segundos);
        }
    }

    // Hibrido em sombra: perto pesa a velocidade do veiculo, longe pesa a
    // tabela de trechos. Peso da velocidade cai de 0,8 ate 2 min de
    // horizonte para 0,2 a partir de 10 min, transicao linear entre os dois.
    // Sem velocidade confiavel nao ha hibrido: cobertura honesta, sem fingir
    // mistura com fallback.
    public static DateTimeOffset? EstimarHibrido(EventoParadaDto evento,
        EstimativaCandidatoTrechos candidato, DateTimeOffset agora)
    {
        if (!evento.VelocidadeVeiculoConfiavel
            || evento.VelocidadeVeiculoKmh is not { } kmh
            || !double.IsFinite(kmh) || kmh is < 1 or > 80
            || candidato.DistanciaRestanteMetros <= 0
            || candidato.Segundos <= 0)
            return null;
        var segundosVelocidade = candidato.DistanciaRestanteMetros / (kmh / 3.6);
        var horizonteMin = candidato.Segundos / 60;
        var pesoVelocidade = horizonteMin <= 2 ? 0.8
            : horizonteMin >= 10 ? 0.2
            : 0.8 - (horizonteMin - 2) / 8 * 0.6;
        var segundos = pesoVelocidade * segundosVelocidade
            + (1 - pesoVelocidade) * candidato.Segundos;
        return double.IsFinite(segundos) && segundos > 0
            ? agora.AddSeconds(segundos) : null;
    }

    // Drena os deltas de trecho para gravacao em lote no flush do shadow.
    public IReadOnlyList<TrechoAgregado> DrenarDeltas()
    {
        lock (_gate)
        {
            var resultado = _deltas.Select(par => new TrechoAgregado(
                par.Key.CodigoLinha, par.Key.SentidoId, par.Key.PadraoVersaoId,
                par.Key.OrigemId, par.Key.DestinoId, par.Key.TipoDia, par.Key.Faixa,
                par.Value.Contagem, par.Value.Soma, par.Value.SomaQuadrados)).ToArray();
            _deltas.Clear();
            return resultado;
        }
    }
}
