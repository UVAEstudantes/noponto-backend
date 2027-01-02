namespace NoPonto.Application.GPS;

// Persistencia agregada da coleta de continuidade (memoria do veiculo) e
// da ITS direcionada em sombra. Os contadores dessas coletas viviam so no
// processo e sumiam a cada restart/deploy, quebrando qualquer leitura de
// varios dias. Aqui eles viram delta por flush (1 minuto) somado numa
// unica linha por hora e fonte no Postgres: nenhuma linha por evento,
// nenhum veiculo, nenhuma posicao. Com retencao de 90 dias sao no maximo
// 3 fontes x 24 horas x 90 dias = 6.480 linhas, compativel com o servidor
// caseiro. Nada aqui publica posicao nem alimenta ETA, Radar, frequencia
// ou historico; e so a memoria da medicao.
public sealed class ColetaAgregadosOptions
{
    // Ligada por padrao, mas so grava quando a coleta de origem esta ativa:
    // com MemoriaVeiculo e ItsDirecionadaShadow desligadas, o flush nao
    // escreve linha nenhuma (so poda a retencao).
    public bool Enabled { get; set; } = true;
    public int FlushSegundos { get; set; } = 60;
    public int RetencaoDias { get; set; } = 90;
    public bool ConfiguracaoInvalida { get; set; }

    public bool Valid() =>
        FlushSegundos is >= 30 and <= 300
        && RetencaoDias is >= 7 and <= 180;
}

public static class ColetaFontes
{
    public const string Continuidade = "continuidade";
    public const string ItsDirecionada = "its_direcionada";
    public const string FusaoFontes = "fusao_fontes";
}

// Delta de um flush para uma fonte, ja no balde da hora UTC. Contadores
// somam no balde; medidores (foto do instante, ex.: episodios abertos)
// guardam o maximo observado na hora.
public sealed record ColetaAgregadoDelta(
    string Fonte, DateTimeOffset HoraUtc,
    IReadOnlyDictionary<string, long> Contadores,
    IReadOnlyDictionary<string, long> Medidores);

// Lote preparado para gravar. A base de comparacao so avanca no
// Confirmar: se a gravacao falhar, o proximo flush recomputa o delta
// desde a mesma base e nada se perde (no maximo o delta cai no balde da
// hora seguinte se a falha atravessar a virada da hora).
public sealed class ColetaAgregadosLote
{
    internal ColetaAgregadosLote(IReadOnlyList<ColetaAgregadoDelta> deltas,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>> bases)
    {
        Deltas = deltas;
        Bases = bases;
    }

    public IReadOnlyList<ColetaAgregadoDelta> Deltas { get; }
    internal IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>> Bases { get; }
}

public sealed record ColetaAgregadosEstado(
    bool Habilitado, bool ConfiguracaoValida, int FlushSegundos,
    int RetencaoDias, DateTimeOffset? UltimoFlushEm, long TotalFlushes,
    DateTimeOffset? UltimoErroEm, string? UltimoErroTipo);

public sealed class ColetaAgregadosService(ColetaAgregadosOptions options)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, IReadOnlyDictionary<string, long>> _bases =
        new(StringComparer.Ordinal);
    private DateTimeOffset? _ultimoFlushEm, _ultimoErroEm;
    private long _totalFlushes;
    private string? _ultimoErroTipo;

    public ColetaAgregadosOptions Options => options;
    public bool Ativo => options.Enabled && options.Valid()
        && !options.ConfiguracaoInvalida;

    public ColetaAgregadosLote Preparar(DateTimeOffset agora,
        MemoriaVeiculoEstado? continuidade, ItsDirecionadaShadowEstado? its,
        FusaoFontesEstado? fusao = null)
    {
        var hora = new DateTimeOffset(agora.Year, agora.Month, agora.Day,
            agora.Hour, 0, 0, TimeSpan.Zero);
        var deltas = new List<ColetaAgregadoDelta>();
        var bases = new Dictionary<string, IReadOnlyDictionary<string, long>>(
            StringComparer.Ordinal);
        lock (_gate)
        {
            if (continuidade is { Ativo: true })
                Adicionar(ColetaFontes.Continuidade, hora,
                    ContadoresContinuidade(continuidade),
                    MedidoresContinuidade(continuidade), deltas, bases);
            if (its is { Ativo: true })
                Adicionar(ColetaFontes.ItsDirecionada, hora,
                    ContadoresIts(its), MedidoresIts(its), deltas, bases);
            if (fusao is { Ativo: true })
                Adicionar(ColetaFontes.FusaoFontes, hora,
                    new Dictionary<string, long>(fusao.Contadores,
                        StringComparer.Ordinal),
                    new Dictionary<string, long>(fusao.Medidores,
                        StringComparer.Ordinal), deltas, bases);
        }
        return new ColetaAgregadosLote(deltas, bases);
    }

    private void Adicionar(string fonte, DateTimeOffset hora,
        Dictionary<string, long> atuais, Dictionary<string, long> medidores,
        List<ColetaAgregadoDelta> deltas,
        Dictionary<string, IReadOnlyDictionary<string, long>> bases)
    {
        // Sem base (primeiro flush do processo), o delta e o acumulado
        // desde o inicio do processo: e coleta real, so nao atravessou
        // restart nenhum.
        var baseAnterior = _bases.GetValueOrDefault(fonte);
        var delta = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (chave, valor) in atuais)
        {
            var anterior = baseAnterior?.GetValueOrDefault(chave) ?? 0;
            // Contador que andou para tras nao existe nestas coletas; se
            // acontecer, trata o valor atual como delta em vez de gravar
            // numero negativo no agregado.
            var diferenca = valor >= anterior ? valor - anterior : valor;
            if (diferenca > 0) delta[chave] = diferenca;
        }
        deltas.Add(new ColetaAgregadoDelta(fonte, hora, delta, medidores));
        bases[fonte] = atuais;
    }

    public void Confirmar(ColetaAgregadosLote lote, DateTimeOffset agora)
    {
        lock (_gate)
        {
            foreach (var (fonte, baseNova) in lote.Bases)
                _bases[fonte] = baseNova;
            _ultimoFlushEm = agora;
            _totalFlushes++;
        }
    }

    public void RegistrarErro(DateTimeOffset agora, string tipo)
    {
        lock (_gate)
        {
            _ultimoErroEm = agora;
            _ultimoErroTipo = tipo;
        }
    }

    public ColetaAgregadosEstado Estado()
    {
        lock (_gate)
            return new ColetaAgregadosEstado(
                options.Enabled,
                options.Valid() && !options.ConfiguracaoInvalida,
                options.FlushSegundos, options.RetencaoDias,
                _ultimoFlushEm, _totalFlushes, _ultimoErroEm, _ultimoErroTipo);
    }

    // Mescla do balde da hora: contador soma, medidor fica com o maximo.
    // Usada pelo repositorio na gravacao e na leitura resumida.
    public static Dictionary<string, long> MesclarContadores(
        IEnumerable<KeyValuePair<string, long>> atuais,
        IEnumerable<KeyValuePair<string, long>> delta)
    {
        var resultado = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (chave, valor) in atuais)
            resultado[chave] = resultado.GetValueOrDefault(chave) + valor;
        foreach (var (chave, valor) in delta)
            resultado[chave] = resultado.GetValueOrDefault(chave) + valor;
        return resultado;
    }

    public static Dictionary<string, long> MesclarMedidores(
        IEnumerable<KeyValuePair<string, long>> atuais,
        IEnumerable<KeyValuePair<string, long>> novos)
    {
        var resultado = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (chave, valor) in atuais)
            resultado[chave] = Math.Max(resultado.GetValueOrDefault(chave), valor);
        foreach (var (chave, valor) in novos)
            resultado[chave] = Math.Max(resultado.GetValueOrDefault(chave), valor);
        return resultado;
    }

    internal static Dictionary<string, long> ContadoresContinuidade(
        MemoriaVeiculoEstado e)
    {
        var funil = e.Funil;
        return new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["ciclos_observados"] = e.CiclosObservados,
            ["observacoes"] = e.Observacoes,
            ["fora_de_ordem_ignoradas"] = e.ForaDeOrdemIgnoradas,
            ["descartes_overflow"] = e.DescartesOverflow,
            ["sumiu_da_fonte"] = e.SumiuDaFonte,
            ["voltou_sem_sentido"] = e.VoltouSemSentido,
            ["voltou_outro_sentido"] = e.VoltouOutroSentido,
            ["conflitos_entre_fontes"] = e.ConflitosEntreFontes,
            ["recuperados"] = e.Recuperados,
            ["episodios_expirados"] = e.EpisodiosExpirados,
            ["funil_entrada_bruta"] = funil?.EntradaBruta ?? 0,
            ["funil_apos_dedupe"] = funil?.AposDedupe ?? 0,
            ["funil_gps_velho"] = funil?.GpsVelho ?? 0,
            ["funil_timestamp_ignorado"] = funil?.TimestampIgnorado ?? 0,
            ["funil_sem_enriquecimento"] = funil?.SemEnriquecimento ?? 0,
            ["funil_enriquecido_com_sentido"] = funil?.EnriquecidoComSentido ?? 0,
            ["funil_enriquecido_sem_sentido"] = funil?.EnriquecidoSemSentido ?? 0,
            ["presenca_bruta_observacoes"] = e.PresencaBrutaObservacoes,
            ["presenca_bruta_overflow"] = e.PresencaBrutaOverflow,
            ["presenca_bruta_expirados"] = e.PresencaBrutaExpirados,
            ["terminal_candidatos"] = e.TerminalCandidatos,
            ["terminal_retornos_outro_sentido"] = e.TerminalRetornosOutroSentido,
            ["terminal_permanencia_ate_60s"] = e.TerminalPermanenciaAte60s,
            ["terminal_permanencia_61_180s"] = e.TerminalPermanencia61a180s,
            ["terminal_permanencia_181_300s"] = e.TerminalPermanencia181a300s,
            ["terminal_permanencia_301_600s"] = e.TerminalPermanencia301a600s,
            ["terminal_permanencia_acima_600s"] =
                e.TerminalPermanenciaAcima600s,
            ["terminal_permanencia_soma_segundos"] =
                e.TerminalPermanenciaSomaSegundos,
            ["terminal_saiu_mesmo_sentido"] = e.TerminalSaiuMesmoSentido,
            ["terminal_expirados"] = e.TerminalExpirados,
            ["heranca_simulada_180s"] = e.HerancaSimulada180s,
            ["heranca_acertou"] = e.HerancaAcertou,
            ["heranca_divergiu"] = e.HerancaDivergiu,
            ["heranca_sem_retorno"] = e.HerancaSemRetorno,
        };
    }

    internal static Dictionary<string, long> MedidoresContinuidade(
        MemoriaVeiculoEstado e) => new(StringComparer.Ordinal)
    {
        ["veiculos"] = e.Veiculos,
        ["confirmados"] = e.Confirmados,
        ["herdados"] = e.Herdados,
        ["presenca_bruta_veiculos"] = e.PresencaBrutaVeiculos,
        ["ausentes_ate_60s"] = e.AusentesAte60s,
        ["ausentes_61_120s"] = e.Ausentes61a120s,
        ["ausentes_121_300s"] = e.Ausentes121a300s,
        ["ausentes_acima_300s"] = e.AusentesAcima300s,
        ["terminal_em_permanencia"] = e.TerminalEmPermanencia,
    };

    internal static Dictionary<string, long> ContadoresIts(
        ItsDirecionadaShadowEstado e)
    {
        var contadores = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["ciclos_observados"] = e.CiclosObservados,
            ["ciclos_pausados_fallback"] = e.CiclosPausadosFallback,
            ["descartes_overflow"] = e.DescartesOverflow,
            ["consultas_http"] = e.ConsultasHttp,
            ["consultas_episodio"] = e.ConsultasEpisodio,
            ["consultas_controle"] = e.ConsultasControle,
            ["consultas_minuto_anterior"] = e.ConsultasMinutoAnterior,
            ["consultas_fallback_minuto_2"] = e.ConsultasFallbackMinuto2,
            ["rodadas_sem_orcamento"] = e.RodadasSemOrcamento,
            ["nao_achado_episodio"] = e.NaoAchadoEpisodio,
            ["nao_achado_controle"] = e.NaoAchadoControle,
            ["provider_incompleto"] = e.ProviderIncompleto,
            ["provider_pending"] = e.ProviderPending,
            ["falhas_http"] = e.FalhasHttp,
            ["falhas_timeout"] = e.FalhasTimeout,
            ["falhas_429"] = e.Falhas429,
            ["registros_brutos"] = e.RegistrosBrutos,
            ["registros_apos_dedupe"] = e.RegistrosAposDedupe,
            ["duplicados_descartados"] = e.DuplicadosDescartados,
            ["registros_outro_veiculo"] = e.RegistrosOutroVeiculo,
            ["registros_invalidos"] = e.RegistrosInvalidos,
            ["posicao_fornecedor_zirix"] = e.PosicaoFornecedorZirix,
            ["posicao_fornecedor_conecta"] = e.PosicaoFornecedorConecta,
            ["posicao_fornecedor_outro"] = e.PosicaoFornecedorOutro,
            ["sentido_zirix_presente"] = e.SentidoZirixPresente,
            ["sentido_zirix_ausente"] = e.SentidoZirixAusente,
            ["route_conecta_presente"] = e.RouteConectaPresente,
            ["trip_conecta_ignorado"] = e.TripConectaIgnorado,
            ["servico_sn884_mapeado"] = e.ServicoSn884Mapeado,
            ["servico_divergente"] = e.ServicoDivergente,
            ["gps_util"] = e.GpsUtil,
            ["gps_velho"] = e.GpsVelho,
            ["gps_futuro"] = e.GpsFuturo,
            ["gps_incoerente"] = e.GpsIncoerente,
            ["achado_nao_confirmado"] = e.AchadoNaoConfirmado,
            ["achado_inutil"] = e.AchadoInutil,
            ["ponte_correta"] = e.PonteCorreta,
            ["ponte_errada"] = e.PonteErrada,
            ["ponte_errada_linha"] = e.PonteErradaLinha,
            ["ponte_errada_sentido"] = e.PonteErradaSentido,
            ["ponte_errada_progresso"] = e.PonteErradaProgresso,
            ["ponte_errada_distancia"] = e.PonteErradaDistancia,
            ["ponte_sem_retorno"] = e.PonteSemRetorno,
            ["ponte_segura_avaliadas"] = e.PonteSegura?.Avaliadas ?? 0,
            ["ponte_segura"] = e.PonteSegura?.Seguras ?? 0,
            ["ponte_segura_recusada_linha"] =
                e.PonteSegura?.RecusadaLinha ?? 0,
            ["ponte_segura_recusada_sentido"] =
                e.PonteSegura?.RecusadaSentido ?? 0,
            ["ponte_segura_recusada_progresso"] =
                e.PonteSegura?.RecusadaProgresso ?? 0,
            ["ponte_segura_recusada_gps"] = e.PonteSegura?.RecusadaGps ?? 0,
            ["ponte_segura_correta"] = e.PonteSegura?.Correta ?? 0,
            ["ponte_segura_errada"] = e.PonteSegura?.Errada ?? 0,
            ["ponte_segura_errada_linha"] = e.PonteSegura?.ErradaLinha ?? 0,
            ["ponte_segura_errada_sentido"] =
                e.PonteSegura?.ErradaSentido ?? 0,
            ["ponte_segura_errada_progresso"] =
                e.PonteSegura?.ErradaProgresso ?? 0,
            ["ponte_segura_errada_distancia"] =
                e.PonteSegura?.ErradaDistancia ?? 0,
            ["ponte_segura_sem_retorno"] = e.PonteSegura?.SemRetorno ?? 0,
            ["ponte_congelada_avaliadas"] = e.PonteCongelada?.Avaliadas ?? 0,
            ["ponte_congelada"] = e.PonteCongelada?.Entradas ?? 0,
            ["ponte_congelada_recusada_ausencia"] =
                e.PonteCongelada?.RecusadaAusencia ?? 0,
            ["ponte_congelada_recusada_linha"] =
                e.PonteCongelada?.RecusadaLinha ?? 0,
            ["ponte_congelada_recusada_sentido"] =
                e.PonteCongelada?.RecusadaSentido ?? 0,
            ["ponte_congelada_recusada_progresso"] =
                e.PonteCongelada?.RecusadaProgresso ?? 0,
            ["ponte_congelada_recusada_gps"] =
                e.PonteCongelada?.RecusadaGps ?? 0,
            ["ponte_congelada_correta"] = e.PonteCongelada?.Correta ?? 0,
            ["ponte_congelada_errada"] = e.PonteCongelada?.Errada ?? 0,
            ["ponte_congelada_errada_linha"] =
                e.PonteCongelada?.ErradaLinha ?? 0,
            ["ponte_congelada_errada_sentido"] =
                e.PonteCongelada?.ErradaSentido ?? 0,
            ["ponte_congelada_errada_progresso"] =
                e.PonteCongelada?.ErradaProgresso ?? 0,
            ["ponte_congelada_errada_distancia"] =
                e.PonteCongelada?.ErradaDistancia ?? 0,
            ["ponte_congelada_sem_retorno"] =
                e.PonteCongelada?.SemRetorno ?? 0,
            ["controle_id_achado"] = e.ControleIdAchado,
            ["controle_gps_util"] = e.ControleGpsUtil,
            ["controle_distancia_ate_100m"] = e.ControleDistanciaAte100m,
            ["controle_distancia_101_300m"] = e.ControleDistancia101a300m,
            ["controle_distancia_301_1000m"] = e.ControleDistancia301a1000m,
            ["controle_distancia_acima_1000m"] = e.ControleDistanciaAcima1000m,
            // Somas em double viram inteiro (metro/segundo) para o
            // agregado ficar so com bigint; a media sai da soma/contagem.
            ["controle_distancia_soma_metros"] =
                (long)Math.Round(e.ControleDistanciaSomaMetros),
            ["controle_atraso_ate_30s"] = e.ControleAtrasoAte30s,
            ["controle_atraso_31_90s"] = e.ControleAtraso31a90s,
            ["controle_atraso_acima_90s"] = e.ControleAtrasoAcima90s,
            ["controle_atraso_soma_segundos"] =
                (long)Math.Round(e.ControleAtrasoSomaSegundos),
            ["controle_sentido_confere"] = e.ControleSentidoConfere,
            ["controle_sentido_divergue"] = e.ControleSentidoDivergue,
            ["controle_sentido_ausente"] = e.ControleSentidoAusente,
        };
        // Estratos de julgamento da ponte: chaves do catalogo fechado
        // de ItsPonteEstratos, sem linha por evento.
        foreach (var estrato in e.PonteEstratos ?? [])
        {
            void Gravar(string metrica, long valor) =>
                contadores[ItsPonteEstratos.Chave(estrato.Escopo,
                    estrato.Dimensao, estrato.Valor, metrica)] = valor;
            Gravar("entradas", estrato.Entradas);
            Gravar("correta", estrato.Correta);
            Gravar("errada", estrato.Errada);
            Gravar("errada_linha", estrato.ErradaLinha);
            Gravar("errada_sentido", estrato.ErradaSentido);
            Gravar("errada_progresso", estrato.ErradaProgresso);
            Gravar("errada_distancia", estrato.ErradaDistancia);
            Gravar("sem_retorno", estrato.SemRetorno);
        }
        foreach (var estrato in e.Estratos)
        {
            var chave = $"estrato_{Sanitizar(estrato.Tipo)}_{Sanitizar(estrato.Faixa)}";
            contadores[$"{chave}_elegiveis"] = estrato.Elegiveis;
            contadores[$"{chave}_consultados"] = estrato.Consultados;
        }
        // providers_status vem da resposta da ITS: chave sanitizada e
        // teto de entradas para o json da hora nao crescer sem limite.
        foreach (var (provider, total) in e.ProvidersStatus
            .OrderBy(x => x.Key, StringComparer.Ordinal).Take(16))
            contadores[$"provider_{Sanitizar(provider)}"] = total;
        return contadores;
    }

    internal static Dictionary<string, long> MedidoresIts(
        ItsDirecionadaShadowEstado e) => new(StringComparer.Ordinal)
    {
        ["veiculos_acompanhados"] = e.VeiculosAcompanhados,
        ["episodios_abertos_sumiu"] = e.EpisodiosAbertosSumiu,
        ["episodios_abertos_sem_sentido"] = e.EpisodiosAbertosSemSentido,
        ["episodios_elegiveis"] = e.EpisodiosElegiveis,
        ["pontes_pendentes"] = e.PontesPendentes,
        ["ponte_segura_pendentes"] = e.PonteSegura?.Pendentes ?? 0,
        ["ponte_congelada_pendentes"] = e.PonteCongelada?.Pendentes ?? 0,
        ["consultas_ultimo_minuto"] = e.ConsultasUltimoMinuto,
        // Maximo 1 na hora = houve pausa por fallback naquela hora.
        ["pausado_fallback"] = e.PausadoFallback ? 1 : 0,
    };

    // "61-120" vira "61_120", ">300" vira "acima_300",
    // "zirix=ok" vira "zirix_ok". So [a-z0-9_], no maximo 48 caracteres.
    internal static string Sanitizar(string valor)
    {
        var limpo = new System.Text.StringBuilder();
        foreach (var c in valor.Trim().ToLowerInvariant())
        {
            if (c == '>') limpo.Append("acima_");
            else if (char.IsAsciiLetterOrDigit(c) || c == '_') limpo.Append(c);
            else limpo.Append('_');
            if (limpo.Length >= 48) break;
        }
        var resultado = limpo.ToString().Trim('_');
        return resultado.Length == 0 ? "outro" : resultado[..Math.Min(48, resultado.Length)];
    }
}
