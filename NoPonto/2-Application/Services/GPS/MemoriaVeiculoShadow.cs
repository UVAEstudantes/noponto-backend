namespace NoPonto.Application.GPS;

// Memoria do veiculo em sombra: episodio de continuidade por veiculo,
// independente da fonte que descreveu o veiculo no ciclo. So observa e
// classifica as perdas de identidade; nao publica nada, nao altera Radar,
// ETA nem a amostragem da coleta do shadow. Desligada por padrao, ligar so
// depois de fechar a leitura da coleta em andamento.
//
// Orcamento para o servidor caseiro: dicionario em memoria com o mesmo teto
// do mapa de identidade do shadow, expiracao por idade e nenhuma consulta
// propria. A memoria le apenas o que o ciclo ja enriqueceu; nunca dispara
// PostGIS, Redis ou rede.
public sealed class MemoriaVeiculoOptions
{
    public bool Enabled { get; set; }
    // Mesmo teto e mesma faixa do MaxVeiculosIdentidade do EtaShadow.
    public int MaxVeiculos { get; set; } = 5000;
    // Episodio sem observacao alem disso expira e sai da memoria.
    public int ExpiracaoMinutos { get; set; } = 30;
    // Campo confirmado vira herdado depois disso sem confirmacao da fonte e
    // expirado depois da expiracao do episodio. Estados discretos, sem score.
    public int ValidadeConfirmadoSegundos { get; set; } = 90;
    // Fonte complementar direcionada da ITS (filtro id_veiculo, medido
    // ~1070x menor que o feed completo na captura offline de 2026-12-21).
    // Nesta fatia e so desenho: a flag existe desligada e nenhuma consulta
    // e feita. Ligar exige a fatia propria, com orcamento de rede medido.
    public bool ItsComplementarEnabled { get; set; }
    public bool ConfiguracaoInvalida { get; set; }

    public bool Valid() =>
        MaxVeiculos is >= 100 and <= 50000
        && ExpiracaoMinutos is >= 5 and <= 240
        && ValidadeConfirmadoSegundos is >= 15 and <= 900;
}

public enum EstadoCampoMemoria { Confirmado, Herdado, Expirado }

// Campo do episodio com proveniencia: valor, fonte que afirmou e quando.
// Campo ausente na observacao nunca apaga o que a memoria sabe; ele apenas
// envelhece de confirmado para herdado e depois para expirado.
public sealed record CampoMemoria<T>(T Valor, string Fonte, DateTimeOffset ConfirmadoEm)
{
    public EstadoCampoMemoria EstadoEm(DateTimeOffset agora, MemoriaVeiculoOptions opcoes)
    {
        var idade = agora - ConfirmadoEm;
        if (idade <= TimeSpan.FromSeconds(opcoes.ValidadeConfirmadoSegundos))
            return EstadoCampoMemoria.Confirmado;
        return idade <= TimeSpan.FromMinutes(opcoes.ExpiracaoMinutos)
            ? EstadoCampoMemoria.Herdado
            : EstadoCampoMemoria.Expirado;
    }
}

public sealed record ContinuidadeFunil(long EntradaBruta, long AposDedupe,
    long GpsVelho, long TimestampIgnorado, long SemEnriquecimento,
    long EnriquecidoComSentido, long EnriquecidoSemSentido);

public sealed record MemoriaVeiculoEstado(
    bool Ativo, bool Habilitado, bool ConfiguracaoValida, bool ItsComplementarEnabled,
    int Veiculos, int MaxVeiculos, long DescartesOverflow,
    long CiclosObservados, long Observacoes, long ForaDeOrdemIgnoradas,
    long SumiuDaFonte, long VoltouSemSentido, long VoltouOutroSentido,
    long ConflitosEntreFontes, long Recuperados, long EpisodiosExpirados,
    int Confirmados, int Herdados, DateTimeOffset? UltimoCicloEm,
    ContinuidadeFunil? Funil = null, long PresencaBrutaObservacoes = 0,
    int PresencaBrutaVeiculos = 0, long PresencaBrutaOverflow = 0,
    long PresencaBrutaExpirados = 0, int AusentesAte60s = 0,
    int Ausentes61a120s = 0, int Ausentes121a300s = 0, int AusentesAcima300s = 0,
    long TerminalCandidatos = 0, long TerminalRetornosOutroSentido = 0,
    long HerancaSimulada180s = 0, long HerancaAcertou = 0,
    long HerancaDivergiu = 0, long HerancaSemRetorno = 0,
    // Permanencia no terminal em sombra: tempo entre entrar no fim da
    // rota (progresso >= 98%) e o desfecho. Faixas e soma so do retorno
    // em outro sentido; saiu no mesmo sentido e expirou sao desfechos
    // a parte, para a media nao misturar populacoes.
    long TerminalPermanenciaAte60s = 0,
    long TerminalPermanencia61a180s = 0,
    long TerminalPermanencia181a300s = 0,
    long TerminalPermanencia301a600s = 0,
    long TerminalPermanenciaAcima600s = 0,
    long TerminalPermanenciaSomaSegundos = 0,
    long TerminalSaiuMesmoSentido = 0,
    long TerminalExpirados = 0,
    int TerminalEmPermanencia = 0);

public sealed class MemoriaVeiculoShadowService(MemoriaVeiculoOptions options)
{
    private sealed class Episodio
    {
        public CampoMemoria<string>? Linha;
        public CampoMemoria<Guid>? Sentido;
        public CampoMemoria<Guid>? Padrao;
        public CampoMemoria<double>? Progresso;
        public DateTimeOffset UltimaObservacaoEm;
        public DateTimeOffset UltimoTimestampGps;
        public bool PresenteNoCicloAnterior;
        public bool Ausente;
        public DateTimeOffset? AusenteDesde;
        public bool TerminalCandidato;
        public DateTimeOffset? TerminalDesde;
        public Guid? HerancaSentido;
        public DateTimeOffset? HerancaDesde;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Episodio> _episodios =
        new(StringComparer.OrdinalIgnoreCase);
    private long _descartesOverflow, _ciclos, _observacoes, _foraDeOrdem;
    private long _sumiu, _voltouSemSentido, _voltouOutroSentido;
    private long _conflitos, _recuperados, _expirados;
    private long _funilEntrada, _funilDedupe, _funilVelho, _funilTimestamp;
    private long _funilSemEnriquecimento, _funilComSentido, _funilSemSentido;
    private readonly Dictionary<string, DateTimeOffset> _presencaBruta =
        new(StringComparer.OrdinalIgnoreCase);
    private long _presencaObservacoes, _presencaOverflow, _presencaExpirados;
    private long _terminalCandidatos, _terminalRetornos;
    private long _terminalAte60, _terminal61a180, _terminal181a300;
    private long _terminal301a600, _terminalAcima600;
    private long _terminalSomaSegundos, _terminalSaiuMesmo, _terminalExpirados;
    private long _herancaSimulada, _herancaAcertou, _herancaDivergiu, _herancaSemRetorno;
    private DateTimeOffset? _ultimoCicloEm;

    public bool Ativo => options.Enabled && options.Valid();

    // Funil reconciliado do ciclo: cada etapa conta a mesma populacao.
    public void ObservarFunil(ContinuidadeFunil funil)
    {
        if (!Ativo) return;
        lock (_gate)
        {
            _funilEntrada += funil.EntradaBruta;
            _funilDedupe += funil.AposDedupe;
            _funilVelho += funil.GpsVelho;
            _funilTimestamp += funil.TimestampIgnorado;
            _funilSemEnriquecimento += funil.SemEnriquecimento;
            _funilComSentido += funil.EnriquecidoComSentido;
            _funilSemSentido += funil.EnriquecidoSemSentido;
        }
    }

    // Presenca antes de dedupe/idade/matching. Nao infere sumico de ciclo
    // parcial: ausencia e apenas idade desde a ultima presenca bruta.
    public void ObservarPresencaBruta(IReadOnlyList<PosicaoVeiculoDto> posicoes,
        DateTimeOffset agora)
    {
        if (!Ativo) return;
        lock (_gate)
        {
            ExpirarPresenca(agora);
            foreach (var p in posicoes)
            {
                if (string.IsNullOrWhiteSpace(p.Ordem)) continue;
                var chave = $"{p.ModalFonte}|{p.Ordem.Trim().ToUpperInvariant()}";
                if (!_presencaBruta.ContainsKey(chave)
                    && _presencaBruta.Count >= options.MaxVeiculos)
                {
                    _presencaOverflow++;
                    continue;
                }
                _presencaBruta[chave] = agora;
                _presencaObservacoes++;
            }
        }
    }

    private void ExpirarPresenca(DateTimeOffset agora)
    {
        var limite = agora.AddMinutes(-options.ExpiracaoMinutos);
        var remover = _presencaBruta.Where(x => x.Value < limite)
            .Select(x => x.Key).ToArray();
        foreach (var chave in remover) _presencaBruta.Remove(chave);
        _presencaExpirados += remover.Length;
    }
    public MemoriaVeiculoOptions Options => options;

    // Um ciclo do polling, com as posicoes ja enriquecidas. Classifica a
    // transicao de cada veiculo e quem sumiu desde o ciclo anterior.
    public void ObservarCiclo(IReadOnlyList<PosicaoVeiculoDto> posicoes, DateTimeOffset agora)
    {
        if (!Ativo) return;
        lock (_gate)
        {
            _ciclos++;
            _ultimoCicloEm = agora;
            var presentes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var posicao in posicoes)
            {
                if (string.IsNullOrWhiteSpace(posicao.Ordem)) continue;
                if (!presentes.Add(posicao.Ordem))
                {
                    // Mesmo veiculo duas vezes no ciclo: divergencia de linha
                    // ou sentido entre as descricoes e conflito, nao sumico.
                    if (_episodios.TryGetValue(posicao.Ordem, out var existente)
                        && Diverge(existente, posicao))
                        _conflitos++;
                    continue;
                }
                Observar(posicao, agora);
            }
            foreach (var (ordem, episodio) in _episodios)
            {
                if (presentes.Contains(ordem)) continue;
                if (episodio.PresenteNoCicloAnterior && !episodio.Ausente)
                {
                    episodio.Ausente = true;
                    episodio.AusenteDesde = agora;
                    _sumiu++;
                }
                episodio.PresenteNoCicloAnterior = false;
            }
            Expirar(agora);
        }
    }

    private void Observar(PosicaoVeiculoDto posicao, DateTimeOffset agora)
    {
        _observacoes++;
        if (!_episodios.TryGetValue(posicao.Ordem, out var episodio))
        {
            if (_episodios.Count >= options.MaxVeiculos)
            {
                _descartesOverflow++;
                return;
            }
            episodio = new Episodio();
            _episodios[posicao.Ordem] = episodio;
        }
        // Observacao fora de ordem nunca regride o estado: GPS mais velho
        // que o ultimo aplicado e ignorado e contado.
        if (posicao.TimestampGps < episodio.UltimoTimestampGps)
        {
            _foraDeOrdem++;
            episodio.PresenteNoCicloAnterior = true;
            return;
        }
        var estavaAusente = episodio.Ausente;
        var sentidoAnterior = episodio.Sentido?.Valor;
        var comSentido = posicao.SentidoId is { } s && s != Guid.Empty;
        if (estavaAusente)
        {
            if (!comSentido) _voltouSemSentido++;
            else if (sentidoAnterior is { } anterior && anterior != posicao.SentidoId)
                _voltouOutroSentido++;
            else _recuperados++;
            episodio.Ausente = false;
            episodio.AusenteDesde = null;
        }
        else if (comSentido && sentidoAnterior is { } anterior
                 && anterior != posicao.SentidoId
                 && episodio.Sentido!.EstadoEm(agora, options) == EstadoCampoMemoria.Confirmado
                 && !string.Equals(episodio.Sentido.Fonte, FonteDe(posicao),
                     StringComparison.OrdinalIgnoreCase))
        {
            // Fontes diferentes afirmando sentidos diferentes ao mesmo
            // tempo: conflito registrado, campo novo vence por ser o ciclo
            // atual, mas a divergencia fica contada.
            _conflitos++;
        }
        if (episodio.HerancaSentido is { } herdado && comSentido)
        {
            if (herdado == posicao.SentidoId) _herancaAcertou++;
            else _herancaDivergiu++;
            episodio.HerancaSentido = null;
            episodio.HerancaDesde = null;
        }
        else if (!comSentido && episodio.HerancaSentido is null
                 && sentidoAnterior is { } confirmado
                 && episodio.Sentido is { } campo
                 && !episodio.TerminalCandidato
                 && (episodio.Linha is null || string.Equals(episodio.Linha.Valor,
                     posicao.CodigoLinha, StringComparison.OrdinalIgnoreCase))
                 && agora - campo.ConfirmadoEm <= TimeSpan.FromSeconds(180))
        {
            // Simulacao apenas: nao publica, nao alimenta ETA/Radar/frequencia.
            episodio.HerancaSentido = confirmado;
            episodio.HerancaDesde = agora;
            _herancaSimulada++;
        }
        if (posicao.PosicaoNaRota is >= 0.98 && !string.Equals(posicao.TopologiaPadrao, "CIRCULAR", StringComparison.OrdinalIgnoreCase) && comSentido
            && !episodio.TerminalCandidato)
        {
            episodio.TerminalCandidato = true;
            episodio.TerminalDesde = agora;
            _terminalCandidatos++;
        }
        else if (episodio.TerminalCandidato && comSentido
                 && sentidoAnterior is { } antesTerminal
                 && antesTerminal != posicao.SentidoId)
        {
            episodio.TerminalCandidato = false;
            _terminalRetornos++;
            if (episodio.TerminalDesde is { } desde)
            {
                var permanencia = Math.Max(0,
                    (agora - desde).TotalSeconds);
                _terminalSomaSegundos += (long)Math.Round(permanencia);
                if (permanencia <= 60) _terminalAte60++;
                else if (permanencia <= 180) _terminal61a180++;
                else if (permanencia <= 300) _terminal181a300++;
                else if (permanencia <= 600) _terminal301a600++;
                else _terminalAcima600++;
            }
            episodio.TerminalDesde = null;
        }
        else if (posicao.PosicaoNaRota is < 0.80)
        {
            if (episodio.TerminalCandidato) _terminalSaiuMesmo++;
            episodio.TerminalCandidato = false;
            episodio.TerminalDesde = null;
        }
        var fonte = FonteDe(posicao);
        if (!string.IsNullOrWhiteSpace(posicao.CodigoLinha))
            episodio.Linha = new CampoMemoria<string>(posicao.CodigoLinha, fonte, agora);
        if (comSentido)
            episodio.Sentido = new CampoMemoria<Guid>(posicao.SentidoId!.Value, fonte, agora);
        if (posicao.PadraoOperacionalId is { } padrao && padrao != Guid.Empty)
            episodio.Padrao = new CampoMemoria<Guid>(padrao, fonte, agora);
        if (posicao.PosicaoNaRota is { } progresso)
            episodio.Progresso = new CampoMemoria<double>(progresso, fonte, agora);
        episodio.UltimaObservacaoEm = agora;
        episodio.UltimoTimestampGps = posicao.TimestampGps;
        episodio.PresenteNoCicloAnterior = true;
    }

    private static bool Diverge(Episodio episodio, PosicaoVeiculoDto posicao)
    {
        if (episodio.Sentido is { } sentido && posicao.SentidoId is { } novo
            && novo != Guid.Empty && sentido.Valor != novo)
            return true;
        return episodio.Linha is { } linha
            && !string.IsNullOrWhiteSpace(posicao.CodigoLinha)
            && !string.Equals(linha.Valor, posicao.CodigoLinha,
                StringComparison.OrdinalIgnoreCase);
    }

    private static string FonteDe(PosicaoVeiculoDto posicao) =>
        string.IsNullOrWhiteSpace(posicao.ProvedorFonte) ? "desconhecida" : posicao.ProvedorFonte;

    private void Expirar(DateTimeOffset agora)
    {
        var limite = agora.AddMinutes(-options.ExpiracaoMinutos);
        List<string>? remover = null;
        foreach (var (ordem, episodio) in _episodios)
            if (episodio.UltimaObservacaoEm < limite)
                (remover ??= []).Add(ordem);
        if (remover is null) return;
        foreach (var ordem in remover)
        {
            if (_episodios[ordem].HerancaSentido is not null) _herancaSemRetorno++;
            if (_episodios[ordem].TerminalCandidato) _terminalExpirados++;
            _episodios.Remove(ordem);
        }
        _expirados += remover.Count;
    }

    public MemoriaVeiculoEstado Estado(DateTimeOffset agora)
    {
        lock (_gate)
        {
            var confirmados = 0;
            var herdados = 0;
            foreach (var episodio in _episodios.Values)
            {
                if (episodio.Sentido is not { } sentido) continue;
                switch (sentido.EstadoEm(agora, options))
                {
                    case EstadoCampoMemoria.Confirmado: confirmados++; break;
                    case EstadoCampoMemoria.Herdado: herdados++; break;
                }
            }
            ExpirarPresenca(agora);
            var aus60 = _presencaBruta.Values.Count(x => agora - x > TimeSpan.FromSeconds(15)
                && agora - x <= TimeSpan.FromSeconds(60));
            var aus120 = _presencaBruta.Values.Count(x => agora - x > TimeSpan.FromSeconds(60)
                && agora - x <= TimeSpan.FromSeconds(120));
            var aus300 = _presencaBruta.Values.Count(x => agora - x > TimeSpan.FromSeconds(120)
                && agora - x <= TimeSpan.FromSeconds(300));
            var ausMais = _presencaBruta.Values.Count(x => agora - x > TimeSpan.FromSeconds(300));
            return new MemoriaVeiculoEstado(
                Ativo, options.Enabled,
                options.Valid() && !options.ConfiguracaoInvalida,
                options.ItsComplementarEnabled,
                _episodios.Count, options.MaxVeiculos, _descartesOverflow,
                _ciclos, _observacoes, _foraDeOrdem, _sumiu, _voltouSemSentido,
                _voltouOutroSentido, _conflitos, _recuperados, _expirados,
                confirmados, herdados, _ultimoCicloEm,
                new ContinuidadeFunil(_funilEntrada, _funilDedupe, _funilVelho,
                    _funilTimestamp, _funilSemEnriquecimento, _funilComSentido,
                    _funilSemSentido),
                _presencaObservacoes, _presencaBruta.Count, _presencaOverflow,
                _presencaExpirados, aus60, aus120, aus300, ausMais,
                _terminalCandidatos, _terminalRetornos, _herancaSimulada,
                _herancaAcertou, _herancaDivergiu, _herancaSemRetorno,
                _terminalAte60, _terminal61a180, _terminal181a300,
                _terminal301a600, _terminalAcima600, _terminalSomaSegundos,
                _terminalSaiuMesmo, _terminalExpirados,
                _episodios.Values.Count(x => x.TerminalCandidato));
        }
    }
}
