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

public sealed record MemoriaVeiculoEstado(
    bool Ativo, bool Habilitado, bool ConfiguracaoValida, bool ItsComplementarEnabled,
    int Veiculos, int MaxVeiculos, long DescartesOverflow,
    long CiclosObservados, long Observacoes, long ForaDeOrdemIgnoradas,
    long SumiuDaFonte, long VoltouSemSentido, long VoltouOutroSentido,
    long ConflitosEntreFontes, long Recuperados, long EpisodiosExpirados,
    int Confirmados, int Herdados, DateTimeOffset? UltimoCicloEm);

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
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Episodio> _episodios =
        new(StringComparer.OrdinalIgnoreCase);
    private long _descartesOverflow, _ciclos, _observacoes, _foraDeOrdem;
    private long _sumiu, _voltouSemSentido, _voltouOutroSentido;
    private long _conflitos, _recuperados, _expirados;
    private DateTimeOffset? _ultimoCicloEm;

    public bool Ativo => options.Enabled && options.Valid();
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
        foreach (var ordem in remover) _episodios.Remove(ordem);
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
            return new MemoriaVeiculoEstado(
                Ativo, options.Enabled,
                options.Valid() && !options.ConfiguracaoInvalida,
                options.ItsComplementarEnabled,
                _episodios.Count, options.MaxVeiculos, _descartesOverflow,
                _ciclos, _observacoes, _foraDeOrdem, _sumiu, _voltouSemSentido,
                _voltouOutroSentido, _conflitos, _recuperados, _expirados,
                confirmados, herdados, _ultimoCicloEm);
        }
    }
}
