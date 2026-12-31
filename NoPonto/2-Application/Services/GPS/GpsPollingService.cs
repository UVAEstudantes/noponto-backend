using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NoPonto.API.Hubs;
using NoPonto.Data.Repositories;
using NoPonto.Application.Health;

namespace NoPonto.Application.GPS;

public sealed class GpsPollingService : BackgroundService
{
    private readonly AdaptiveEtaShadowWorker? _adaptiveShadow;
    private readonly GpsSppoSnapshotStore _snapshotSppo;
    private readonly IDistributedCache _cache;
    private readonly GpsSignalRPublisher _signalR;
    private readonly ILogger<GpsPollingService> _logger;
    private readonly IOptionsMonitor<GpsPollingOptions> _opcoesMonitor;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly GpsEnriquecimentoService _enriquecedor;
    private readonly Dictionary<string, string> _linhaPorVeiculo =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly GpsEtaClient _etaClient;
    private readonly IStatusGpsSource _brtSource;
    private readonly IStatusGpsSource? _vltSource;
    private readonly TransportSourceHealth? _health;
    private readonly bool _gtfsRealtimeSelected;
    private readonly bool _gtfsBusSelected;
    private readonly bool _busSnapshotWakeup;
    private readonly GpsBrtPollingGate _brtGate = new();

    private readonly IPosicaoVeiculoCacheRepository _posicaoCache;
    private readonly ViagemObservadaService _viagemObservada;
    private readonly ITelemetriaMlIngress? _telemetriaMl;
    private readonly CorrecaoTemporalPosicaoCoordinator? _correcaoTemporal;
    private readonly IPositionCorrectionShadowIngress? _shadowIngress;
    private readonly IOptionsMonitor<CorrecaoTemporalPosicaoOptions>? _shadowOptions;
    private readonly IGpsStructuralHintResolver? _structuralHintResolver;
    private readonly GpsStructuralHintMetrics? _structuralHintMetrics;
    private readonly EtaV2ShadowService? _etaV2Shadow;
    private readonly ITelemetriaMlSamplingPolicy? _telemetriaMlSampling;
    private readonly TelemetriaMlMetrics? _telemetriaMlMetrics;
    private readonly IRetryOperacionalGps? _retryOperacional;
    private readonly GpsCorrelatedDiagnostics? _correlatedDiagnostics;
    private readonly IOptions<PhysicalEtaOptions>? _physicalEtaOptions;
    private readonly HistoricalEtaShadow? _historicalEtaShadow;
    private readonly EtaShadowService? _etaShadow;
    private readonly MemoriaVeiculoShadowService? _memoriaVeiculo;
    private readonly ItsDirecionadaShadowService? _itsDirecionada;
    private long _ultimoErroSamplingLogUnixMinute = long.MinValue;

    public GpsPollingService(
        GpsSppoSnapshotStore snapshotSppo,
        IDistributedCache cache,
        IHubContext<GpsHub> hubContext,
        ILogger<GpsPollingService> logger,
        IOptionsMonitor<GpsPollingOptions> opcoes,
        IServiceScopeFactory scopeFactory,
        GpsEnriquecimentoService enriquecedor,
        GpsEtaClient etaClient,
        IGpsSourceResolver sourceResolver,
        IPosicaoVeiculoCacheRepository posicaoCache,
        ViagemObservadaService viagemObservada,
        ITelemetriaMlIngress? telemetriaMl = null,
        CorrecaoTemporalPosicaoCoordinator? correcaoTemporal = null,
        IPositionCorrectionShadowIngress? shadowIngress = null,
        IOptionsMonitor<CorrecaoTemporalPosicaoOptions>? shadowOptions = null,
        IGpsStructuralHintResolver? structuralHintResolver = null,
        GpsStructuralHintMetrics? structuralHintMetrics = null,
        EtaV2ShadowService? etaV2Shadow = null,
        ITelemetriaMlSamplingPolicy? telemetriaMlSampling = null,
        TelemetriaMlMetrics? telemetriaMlMetrics = null,
        IRetryOperacionalGps? retryOperacional = null,
        GpsCorrelatedDiagnostics? correlatedDiagnostics = null,
        IOptions<PhysicalEtaOptions>? physicalEtaOptions = null,
        HistoricalEtaShadow? historicalEtaShadow = null, AdaptiveEtaShadowWorker? adaptiveShadow = null,
        TransportSourceHealth? health = null, EtaShadowService? etaShadow = null,
        MemoriaVeiculoShadowService? memoriaVeiculo = null, VltItsGpsSource? vltSource = null,
        ItsDirecionadaShadowService? itsDirecionada = null)
    {
        _snapshotSppo = snapshotSppo;
        _cache = cache;
        _signalR = new(cache, hubContext, snapshotSppo?.Trace);
        _logger = logger;
        _opcoesMonitor = opcoes;
        _scopeFactory = scopeFactory;
        _enriquecedor = enriquecedor;
        _etaClient = etaClient;
        _brtSource = sourceResolver.GetPrimary(GpsModalNames.Brt) as IStatusGpsSource
            ?? throw new InvalidOperationException(
                "A fonte GPS primária BRT precisa expor status para preservar o cache/fail-open operacional.");
        var busSource = sourceResolver.GetPrimary(GpsModalNames.Bus);
        _gtfsBusSelected = busSource is GtfsRealtimeGpsSource;
        _busSnapshotWakeup = _gtfsBusSelected || (busSource is ISnapshotGpsSource
            && string.Equals(busSource.Name, GpsSourceNames.ItsCurrent, StringComparison.OrdinalIgnoreCase));
        _gtfsRealtimeSelected = _brtSource is GtfsRealtimeGpsSource || _gtfsBusSelected;
        _posicaoCache = posicaoCache;
        _viagemObservada = viagemObservada;
        _telemetriaMl = telemetriaMl;
        _correcaoTemporal = correcaoTemporal;
        _shadowIngress = shadowIngress;
        _shadowOptions = shadowOptions;
        _structuralHintResolver = structuralHintResolver;
        _structuralHintMetrics = structuralHintMetrics;
        _etaV2Shadow = etaV2Shadow;
        _telemetriaMlSampling = telemetriaMlSampling;
        _telemetriaMlMetrics = telemetriaMlMetrics;
        _retryOperacional = retryOperacional;
        _correlatedDiagnostics = correlatedDiagnostics;
        _physicalEtaOptions = physicalEtaOptions;
        _historicalEtaShadow = historicalEtaShadow;
        _etaShadow = etaShadow;
        _memoriaVeiculo = memoriaVeiculo;
        _itsDirecionada = itsDirecionada;
        _adaptiveShadow = adaptiveShadow;
        _health = health;
        _vltSource = vltSource;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opcoesInicio = _opcoesMonitor.CurrentValue;

        _logger.LogInformation(
            "GpsPollingService iniciado — intervalo: {intervalo}s | TTL ativo: {ativo}s | " +
            "TTL recente: {recente}s | " +
            "max idade GPS: {maxIdade}s | vel. máxima: {vmax} km/h | " +
            "enriquecerTodas: {todas}",
            opcoesInicio.IntervaloSegundos,
            opcoesInicio.TtlAtivoSegundos,
            opcoesInicio.TtlRecenteSegundos,
            opcoesInicio.MaxIdadeGpsSegundos,
            opcoesInicio.VelocidadeMaximaKmh,
            opcoesInicio.EnriquecerTodasLinhas);

        long? inicioCicloAnterior = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            var inicioCiclo = System.Diagnostics.Stopwatch.GetTimestamp();
            var startToStart = inicioCicloAnterior.HasValue
                ? System.Diagnostics.Stopwatch.GetElapsedTime(inicioCicloAnterior.Value, inicioCiclo)
                : (TimeSpan?)null;
            inicioCicloAnterior = inicioCiclo;
            var agora = DateTimeOffset.UtcNow;
            var opcoes = _opcoesMonitor.CurrentValue;
            var cicloConcluidoNormalmente = false;
            try
            {
                cicloConcluidoNormalmente = await ProcessarCicloAsync(
                    agora, opcoes, inicioCiclo, startToStart, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Falha no ciclo de polling GPS.");
            }

            var duracao = System.Diagnostics.Stopwatch.GetElapsedTime(inicioCiclo);
            var delay = CalcularDelayProximoCiclo(
                TimeSpan.FromSeconds(opcoes.IntervaloSegundos), duracao,
                cicloConcluidoNormalmente, stoppingToken.IsCancellationRequested,
                _gtfsRealtimeSelected ? TimeSpan.FromSeconds(5) : TimeSpan.Zero);
            if (_gtfsRealtimeSelected && cicloConcluidoNormalmente
                && duracao >= TimeSpan.FromSeconds(opcoes.IntervaloSegundos))
                _logger.LogWarning("GTFSRT polling exceeded cadence: elapsed_ms={elapsed}, recovery_rest_ms={rest}; no overlapping cycle or historical catch-up.",
                    duracao.TotalMilliseconds, delay.TotalMilliseconds);
            if (delay <= TimeSpan.Zero)
                continue;

            try
            {
                await AguardarProximoCicloAsync(delay, cicloConcluidoNormalmente
                    && duracao < TimeSpan.FromSeconds(opcoes.IntervaloSegundos), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        _logger.LogInformation("GpsPollingService encerrado.");
    }

    internal async Task AguardarProximoCicloAsync(TimeSpan delay, bool repousoNormal,
        CancellationToken ct, TimeProvider? relogio = null)
    {
        var clock = relogio ?? TimeProvider.System;
        if (!_busSnapshotWakeup || !repousoNormal)
        {
            await Task.Delay(delay, clock, ct);
            return;
        }
        try
        {
            await _snapshotSppo.AguardarPublicacaoAsync().WaitAsync(delay, clock, ct);
        }
        catch (TimeoutException) { } // Normal periodic wakeup; cancellation still propagates.
    }

    internal static TimeSpan CalcularDelayProximoCiclo(
        TimeSpan intervalo, TimeSpan duracao, bool cicloConcluidoNormalmente, bool cancelado = false,
        TimeSpan descansoAposExcesso = default)
    {
        if (cancelado) return TimeSpan.Zero;
        if (!cicloConcluidoNormalmente) return intervalo;
        var restante = intervalo - duracao;
        return restante > TimeSpan.Zero ? restante
            : descansoAposExcesso > TimeSpan.Zero ? descansoAposExcesso : TimeSpan.Zero;
    }

    private async Task<bool> ProcessarCicloAsync(
        DateTimeOffset agora,
        GpsPollingOptions opcoes,
        long inicioCicloTimestamp,
        TimeSpan? startToStart,
        CancellationToken ct)
    {
        var performance = new GpsCicloPerformance(
            agora, (long)opcoes.IntervaloSegundos * 1000)
        {
            StartToStartMs = startToStart.HasValue ? (long)startToStart.Value.TotalMilliseconds : null,
        };
        if (_retryOperacional is not null)
        {
            using var diagnosticoRetry = GpsCommitPerformanceContext.PushDiagnostic(performance, retry: true);
            await _retryOperacional.ExecutarCicloAsync(ct);
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var cicloConcluidoNormalmente = false;
        LoteSppoSnapshot? loteSppo = null;

        try
        {
        var inicioEtapa = System.Diagnostics.Stopwatch.GetTimestamp();
        loteSppo = LerSnapshotPendente(_snapshotSppo);
        var snapshotLidoEm = DateTimeOffset.UtcNow;
        performance.SnapshotSppoConsumido = loteSppo is not null;
        performance.SnapshotSppoMs = (long)System.Diagnostics.Stopwatch
            .GetElapsedTime(inicioEtapa).TotalMilliseconds;

        inicioEtapa = System.Diagnostics.Stopwatch.GetTimestamp();
        var brtPolling = await ObterBrtAsync(opcoes, ct);
        var resultadoBrt = brtPolling.ResultadoEfetivo;
        performance.BrtConsultasHttp = brtPolling.ConsultaHttpReal ? 1 : 0;
        performance.BrtCacheReutilizacoes = brtPolling.CacheReutilizado ? 1 : 0;
        performance.BrtCacheIdadeMs = brtPolling.IdadeCache.HasValue
            ? (long)brtPolling.IdadeCache.Value.TotalMilliseconds : null;
        performance.BrtResultadoConsulta = brtPolling.ResultadoConsulta;
        var falhaBrtSemCache = brtPolling.ResultadoConsulta == StatusFonteGps.Falha
            && !brtPolling.CacheReutilizado;
        performance.FontesBrtMs = (long)System.Diagnostics.Stopwatch
            .GetElapsedTime(inicioEtapa).TotalMilliseconds;
        // A BUS snapshot can arrive while BRT is awaited. Keep an already selected
        // generation, otherwise include the pending batch before freezing this cycle's input.
        if (loteSppo is null)
        {
            loteSppo = LerSnapshotPendente(_snapshotSppo);
            snapshotLidoEm = DateTimeOffset.UtcNow;
        }
        performance.SnapshotSppoConsumido = loteSppo is not null;
        if (loteSppo is not null)
            _logger.LogInformation("BUS handoff consumed: generation={generation}, handoff_wait_ms={wait:F0}; acquisition and processing are separate stages.",
                loteSppo.Geracao, Math.Max(0, (snapshotLidoEm - loteSppo.ColetaConcluidaEmUtc).TotalMilliseconds));
        _logger.LogInformation(
            "Coleta GPS: SPPO snapshot={statusSppo} (geracao={geracaoSppo}, posicoes={posicoesSppo}); " +
            "BRT efetivo={statusBrt} ({duracaoBrt:F0}ms), consulta={consultaBrt}, " +
            "cache_reutilizado={cacheBrt}, cache_idade_ms={cacheIdadeBrt}, motivo={motivoBrt}",
            loteSppo is null ? "sem_nova_geracao" : "novo",
            loteSppo?.Geracao,
            loteSppo?.Posicoes.Count ?? 0,
            resultadoBrt.Status, resultadoBrt.Duracao.TotalMilliseconds,
            brtPolling.ResultadoConsulta?.ToString() ?? "nao_realizada",
            brtPolling.CacheReutilizado, brtPolling.IdadeCache?.TotalMilliseconds,
            brtPolling.MotivoFalhaConsulta);

        inicioEtapa = System.Diagnostics.Stopwatch.GetTimestamp();
        if (loteSppo is not null) _snapshotSppo.Trace?.Record("polling", loteSppo.Posicoes, loteSppo.Geracao);
        var posicoesVlt = await ObterVltAsync(ct);
        var posicoes = (loteSppo?.Posicoes ?? []).Concat(resultadoBrt.Posicoes).Concat(posicoesVlt).ToList();
        performance.Entrada = posicoes.Count;
        try { _memoriaVeiculo?.ObservarPresencaBruta(posicoes, agora); } catch { }

        if (posicoes.Count == 0)
        {
            performance.NormalizacaoMs = (long)System.Diagnostics.Stopwatch
                .GetElapsedTime(inicioEtapa).TotalMilliseconds;
            performance.MatchingDiagnostics.EnrichmentComplete = true;
            await _signalR.PublicarAsync([], new(StringComparer.OrdinalIgnoreCase),
                new GpsRecenteCicloCache(_cache, performance), performance, GpsHub.AssinaturasAtivas, ct);
            ConfirmarSnapshotProcessado(loteSppo);
            cicloConcluidoNormalmente = !falhaBrtSemCache;
            return cicloConcluidoNormalmente;
        }

        // ── Mais recente por veículo ──────────────────────────────────────────
        var maisRecentes = posicoes
            .GroupBy(p => p.Ordem, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(p => p.TimestampGps).First())
            .ToList();

        // ── Filtra posições com timestamp GPS muito antigo ────────────────────
        var idadeMaxima = TimeSpan.FromSeconds(opcoes.MaxIdadeGpsSegundos);
        var descartadosPorIdade = 0;

        var maisRecentesFiltrados = maisRecentes
            .Where(p =>
            {
                performance.MatchingDiagnostics.RegisterStage(p.ModalFonte, MatchingStage.Input);
                var idade = agora - p.TimestampGps;
                if (idade <= idadeMaxima) return true;
                descartadosPorIdade++;
                performance.MatchingDiagnostics.RegisterStage(p.ModalFonte, MatchingStage.AgeRejected);
                _logger.LogDebug(
                    "Veículo {ordem} descartado: GPS {idade:F0}s atrás (máx {max}s)",
                    p.Ordem, idade.TotalSeconds, opcoes.MaxIdadeGpsSegundos);
                return false;
            })
            .ToList();
        performance.Validas = maisRecentesFiltrados.Count;
        _snapshotSppo.Trace?.Record("age_valid", maisRecentesFiltrados);
        performance.NormalizacaoMs = (long)System.Diagnostics.Stopwatch
            .GetElapsedTime(inicioEtapa).TotalMilliseconds;

        if (descartadosPorIdade > 0)
            _logger.LogInformation(
                "Descartados {qtd} veículos com GPS > {max}s atrás",
                descartadosPorIdade, opcoes.MaxIdadeGpsSegundos);

        if (maisRecentesFiltrados.Count == 0)
        {
            performance.MatchingDiagnostics.EnrichmentComplete = true;
            await _signalR.PublicarAsync([], new(StringComparer.OrdinalIgnoreCase),
                new GpsRecenteCicloCache(_cache, performance), performance, GpsHub.AssinaturasAtivas, ct);
            ConfirmarSnapshotProcessado(loteSppo);
            cicloConcluidoNormalmente = !falhaBrtSemCache;
            return cicloConcluidoNormalmente;
        }

        // ── 1. Leitura paralela dos estados anteriores no Redis ───────────────
        inicioEtapa = System.Diagnostics.Stopwatch.GetTimestamp();
        performance.RedisLeiturasIniciais = maisRecentesFiltrados.Count;
        var leiturasAnteriores = await Task.WhenAll(
            maisRecentesFiltrados.Select(p =>
                _cache.GetStringAsync(ChaveVeiculoAtivo(p.Ordem), ct)));
        var (anteriores, watermarkPorIndice, chavesWatermark) = await GpsTimestampDeduplication.ReadAsync(
            maisRecentesFiltrados, leiturasAnteriores, _posicaoCache, ct);
        performance.RedisLeiturasIniciais += chavesWatermark;
        var (predecessoresFisicos, leiturasFisicas) = await GpsPhysicalPredecessor.ReadAsync(
            maisRecentesFiltrados, anteriores, watermarkPorIndice, _cache, ct);
        performance.RedisLeiturasIniciais += leiturasFisicas;
        var predecessoresRetidos = predecessoresFisicos
            .Where((p, i) => p is not null && anteriores[i] is null)
            .Select(p => p!.Ordem).ToHashSet(StringComparer.OrdinalIgnoreCase);
        performance.RedisLeituraInicialMs = (long)System.Diagnostics.Stopwatch
            .GetElapsedTime(inicioEtapa).TotalMilliseconds;

        // ── 2. Filtra novas e detecta trocas de linha ─────────────────────────
        var linhasComAssinantes = GpsHub.LinhasComAssinantes;
        var paraProcessar = new List<(PosicaoVeiculoDto Nova, PosicaoVeiculoDto? Anterior)>();
        var trocouDeLinha = new List<(string Ordem, string LinhaAntiga)>();

        for (int i = 0; i < maisRecentesFiltrados.Count; i++)
        {
            var nova = maisRecentesFiltrados[i];
            var anterior = anteriores[i];
            var ignorarTimestamp = GpsTimestampDeduplication.ShouldIgnore(nova.TimestampGps, anterior, watermarkPorIndice[i]);
            if (_correlatedDiagnostics?.Active == true)
                _correlatedDiagnostics.BrtRead(nova, leiturasAnteriores[i], anterior, watermarkPorIndice[i], ignorarTimestamp,
                    performance.CycleId);
            if (ignorarTimestamp)
            {
                performance.MatchingDiagnostics.RegisterStage(nova.ModalFonte, MatchingStage.TimestampIgnored);
                continue;
            }

            if (_linhaPorVeiculo.TryGetValue(nova.Ordem, out var linhaAnterior)
                && !string.Equals(linhaAnterior, nova.CodigoLinha, StringComparison.OrdinalIgnoreCase))
            {
                trocouDeLinha.Add((nova.Ordem, linhaAnterior));
            }
            _linhaPorVeiculo[nova.Ordem] = nova.CodigoLinha;

            paraProcessar.Add((nova, predecessoresFisicos[i]));
        }
        performance.Novas = paraProcessar.Count;
        _snapshotSppo.Trace?.Record("timestamp_new", paraProcessar.Select(x => x.Nova));

        if (trocouDeLinha.Count > 0)
        {
            inicioEtapa = System.Diagnostics.Stopwatch.GetTimestamp();
            await LimparVeiculosDeLinhasAntigasAsync(trocouDeLinha, opcoes, ct, performance);
            performance.IndicesLinhaMs += (long)System.Diagnostics.Stopwatch
                .GetElapsedTime(inicioEtapa).TotalMilliseconds;
        }

        // ── 3. Separa para enriquecimento ─────────────────────────────────────
        // Se EnriquecerTodasLinhas=true, enriquece tudo independente de assinantes.
        // Útil para coletar histórico de passagens para o ML.
        List<(PosicaoVeiculoDto Nova, PosicaoVeiculoDto? Anterior)> paraEnriquecer;
        List<(PosicaoVeiculoDto Nova, PosicaoVeiculoDto? Anterior)> semEnriquecimento;

        if (opcoes.EnriquecerTodasLinhas)
        {
            paraEnriquecer = paraProcessar;
            semEnriquecimento = new List<(PosicaoVeiculoDto, PosicaoVeiculoDto?)>();
        }
        else
        {
            paraEnriquecer = paraProcessar
                .Where(x => linhasComAssinantes.Contains(x.Nova.CodigoLinha))
                .ToList();
            semEnriquecimento = paraProcessar
                .Where(x => !linhasComAssinantes.Contains(x.Nova.CodigoLinha))
                .ToList();
        }

        // ── 4. Enriquecimento PostGIS paralelo ────────────────────────────────
        ResultadoEnriquecimentoGps[] enriquecimentos;
        PosicaoVeiculoDto[] resultadosEnriquecidos;
        performance.EnriquecimentoSolicitado = paraEnriquecer.Count;
        foreach (var entrada in paraEnriquecer)
            performance.MatchingDiagnostics.RegisterStage(entrada.Nova.ModalFonte, MatchingStage.Requested);
        ContextoOperacional?[] contextosOperacionais;
        if (paraEnriquecer.Count == 0)
            contextosOperacionais = [];
        else
        {
            var inicioSnapshotOperacional = System.Diagnostics.Stopwatch.GetTimestamp();
            var grauSnapshot = Math.Min(paraEnriquecer.Count, opcoes.GrauParalelismoViagemObservada);
            using var limiteSnapshot = new SemaphoreSlim(grauSnapshot, grauSnapshot);
            contextosOperacionais = await Task.WhenAll(paraEnriquecer.Select(async x =>
            {
                await limiteSnapshot.WaitAsync(ct);
                try { return await _viagemObservada.LerContextoAsync(x.Nova.Ordem, ct); }
                finally { limiteSnapshot.Release(); }
            }));
            performance.RedisLeituraInicialMs += (long)System.Diagnostics.Stopwatch
                .GetElapsedTime(inicioSnapshotOperacional).TotalMilliseconds;
        }
        inicioEtapa = System.Diagnostics.Stopwatch.GetTimestamp();

        if (paraEnriquecer.Count == 0)
        {
            enriquecimentos = [];
            resultadosEnriquecidos = [];
        }
        else
        {
            if (_enriquecedor.MatchingBatchHabilitado)
            {
                var entradas = paraEnriquecer.Select((x, indice) => new EntradaEnriquecimentoGps(
                    MontarComHistorico(x.Nova, x.Anterior),
                    contextosOperacionais[indice])).ToArray();
                enriquecimentos = await _enriquecedor.EnriquecerLoteComContextoAsync(
                    entradas, ct, performance);
            }
            else
            {
                // Caminho produtivo legado: a flag OFF não altera concorrência,
                // ordem, exceptions, chamadas nem métricas do matching individual.
                var grau = Math.Min(paraEnriquecer.Count, opcoes.GrauParalelismoEnriquecimento);
                var semaforo = new SemaphoreSlim(grau, grau);

                enriquecimentos = await GpsMatchingDiagnostics.AwaitAll(
                    paraEnriquecer.Select(async (x, indice) =>
                    {
                        await semaforo.WaitAsync(ct);
                        try
                        {
                            return await _enriquecedor.EnriquecerComContextoAsync(
                                MontarComHistorico(x.Nova, x.Anterior),
                                contextosOperacionais[indice], ct, performance);
                        }
                        finally { semaforo.Release(); }
                    }), performance.MatchingDiagnostics);
            }
            enriquecimentos = enriquecimentos.Select((x, i) =>
            {
                var anterior = paraEnriquecer[i].Anterior;
                var retido = predecessoresRetidos.Contains(x.Posicao.Ordem);
                return x with
                {
                    PredecessorFisico = anterior,
                    Posicao = retido && !GpsPhysicalPredecessor.Continuous(x, anterior!)
                        ? x.Posicao with { MatchingOperacionalPlausivel = false } : x.Posicao,
                };
            }).ToArray();
            resultadosEnriquecidos = enriquecimentos.Select(x => x.Posicao).ToArray();
        }
        performance.MatchingEtapaMs = (long)System.Diagnostics.Stopwatch
            .GetElapsedTime(inicioEtapa).TotalMilliseconds;
        performance.Enriquecidas = resultadosEnriquecidos.Count(p => p.PosicaoNaRota.HasValue);
        try { _etaShadow?.ObservarIdentidade(resultadosEnriquecidos, agora); } catch { }
        try
        {
            _memoriaVeiculo?.ObservarFunil(new ContinuidadeFunil(
                posicoes.Count, maisRecentes.Count, descartadosPorIdade,
                maisRecentesFiltrados.Count - paraProcessar.Count,
                semEnriquecimento.Count,
                resultadosEnriquecidos.Count(x => x.SentidoId is { } sid && sid != Guid.Empty),
                resultadosEnriquecidos.Count(x => x.SentidoId is null || x.SentidoId == Guid.Empty)));
            _memoriaVeiculo?.ObservarCiclo(resultadosEnriquecidos, agora);
        } catch { }
        // Sombra ITS direcionada: so observa o ciclo, nunca altera o
        // operacional; a consulta em si roda no worker dela, fora daqui.
        try { _itsDirecionada?.ObservarCiclo(resultadosEnriquecidos, agora); } catch { }
        performance.MatchingDiagnostics.EnrichmentComplete = true;

        await RegistrarDiagnosticosEstruturaisAsync(resultadosEnriquecidos, ct);

        // Veículos sem enriquecimento: atualiza só o histórico de velocidade
        var resultadosSemEnriquecimento = semEnriquecimento
            .Select(x => _enriquecedor.AtualizarHistoricoVelocidade(
                MontarComHistorico(x.Nova, x.Anterior)))
            .ToList();

        // ── 4.5. Predição de ETA via modelo ML ───────────────────────────────
        if (resultadosEnriquecidos.Length > 0 && _physicalEtaOptions?.Value.Enabled != true)
        {
            inicioEtapa = System.Diagnostics.Stopwatch.GetTimestamp();
            var predicoes = await _etaClient.PredizirLoteAsync(resultadosEnriquecidos, ct, performance);
            performance.EtaEtapaMs = (long)System.Diagnostics.Stopwatch
                .GetElapsedTime(inicioEtapa).TotalMilliseconds;

            if (predicoes.Count > 0)
            {
                resultadosEnriquecidos = resultadosEnriquecidos
                    .Select(v =>
                    {
                        if (!predicoes.TryGetValue(v.Ordem, out var eta))
                            return v;

                        return v with
                        {
                            EtaProximaParadaSegundos = eta.EtaSegundos,
                            EtaConfianca = eta.Confianca,
                        };
                    })
                    .ToArray();
                var porOrdem = resultadosEnriquecidos.ToDictionary(x => x.Ordem,
                    StringComparer.OrdinalIgnoreCase);
                enriquecimentos = enriquecimentos.Select(x => x with
                {
                    Posicao = porOrdem[x.Posicao.Ordem],
                }).ToArray();
            }
        }

        // ── Reconstrói todosProcessados com ETA aplicado ──────────────────────
        var todosProcessados = enriquecimentos
            .Concat(resultadosSemEnriquecimento.Select(x => new ResultadoEnriquecimentoGps(
                x, null, ResultadoProjecaoOperacional.NaoSolicitada())))
            .ToList();

        var capturePhysicalDiagnostic = _historicalEtaShadow?.CapturePhysicalDiagnostics == true;
        if (_physicalEtaOptions?.Value.Enabled == true || capturePhysicalDiagnostic)
        {
            var physicalNow = DateTimeOffset.UtcNow;
            var physicalOptions = _physicalEtaOptions?.Value ?? new PhysicalEtaOptions();
            if ((physicalOptions.AdaptiveShadowEnabled || physicalOptions.HybridShadowEnabled || physicalOptions.HybridPublicEnabled) && _adaptiveShadow is not null)
                _adaptiveShadow.TrySubmit(todosProcessados);
            todosProcessados = todosProcessados.Select(x => PhysicalEta.Apply(x, physicalNow, physicalOptions, capturePhysicalDiagnostic)).ToList();
        }

        _snapshotSppo.Trace?.Record("matched", todosProcessados.Select(x => x.Posicao));
        // C é estritamente auxiliar: com a flag OFF não há leitura, serialização
        // ou cálculo causal. O candidato é preparado antes do CAS B, mas só pode
        // ser persistido depois que B confirmar o aceite da mesma observação.
        var preparacaoCausal = await PrepararEstadoCausalSeHabilitadoAsync(
            todosProcessados.Select(x => x.Posicao).ToArray(), ct);

        // ── 5. Escrita atômica no Redis (CAS por timestamp) ─────────────────────
        var ttlAtivo   = TimeSpan.FromSeconds(opcoes.TtlAtivoSegundos);
        var ttlRecente = TimeSpan.FromSeconds(opcoes.TtlRecenteSegundos);

        inicioEtapa = System.Diagnostics.Stopwatch.GetTimestamp();
        var resultadosGravacao = await ConfirmarLoteDetalhadoAsync(todosProcessados,
            ttlAtivo, ttlRecente, opcoes.GrauParalelismoViagemObservada, ct, performance);
        performance.CommitViagemEtapaMs = (long)System.Diagnostics.Stopwatch
            .GetElapsedTime(inicioEtapa).TotalMilliseconds;

        // Só posições cuja gravação foi CONFIRMADA como aceita avançam para
        // broadcast/histórico. Falha de infraestrutura NUNCA é tratada como
        // "posição aceita" nem como "rejeição normal de GPS antigo" — é logada
        // separadamente e a posição simplesmente não avança neste ciclo.
        var aceitos = new List<PosicaoVeiculoDto>();
        var rejeitadosPorTimestamp = 0;
        var falhasInfraestrutura = 0;

        foreach (var (posicao, resultado) in resultadosGravacao)
        {
            switch (resultado.Status)
            {
                case PosicaoVeiculoCacheStatus.Accepted:
                    aceitos.Add(posicao);
                    break;
                case PosicaoVeiculoCacheStatus.RejectedOlderOrEqual:
                    rejeitadosPorTimestamp++;
                    break;
                case PosicaoVeiculoCacheStatus.InfrastructureFailure:
                    falhasInfraestrutura++;
                    break;
            }
        }

        _snapshotSppo.Trace?.Record("cas_accepted", aceitos);
        _snapshotSppo.Trace?.Record("cas_rejected_timestamp", resultadosGravacao.Where(x => x.Resultado.Status == PosicaoVeiculoCacheStatus.RejectedOlderOrEqual).Select(x => x.Posicao));
        _snapshotSppo.Trace?.Record("cas_infrastructure_failure", resultadosGravacao.Where(x => x.Resultado.Status == PosicaoVeiculoCacheStatus.InfrastructureFailure).Select(x => x.Posicao));

        if (preparacaoCausal is not null && aceitos.Count > 0)
        {
            var estadosAceitos = await _correcaoTemporal!.PersistirAceitosAsync(preparacaoCausal, aceitos, ct);
            ProduzirShadowSeHabilitado(aceitos, estadosAceitos);
        }

        if (rejeitadosPorTimestamp > 0)
            _logger.LogInformation(
                "Ciclo GPS: {qtd} posições rejeitadas por timestamp antigo/igual (concorrência ou duplicata).",
                rejeitadosPorTimestamp);

        if (falhasInfraestrutura > 0)
            _logger.LogWarning(
                "Ciclo GPS: {qtd} posições NÃO puderam ser gravadas por falha de infraestrutura Redis " +
                "(não confundir com rejeição por timestamp — nada foi confirmado para esses veículos neste ciclo).",
                falhasInfraestrutura);

        inicioEtapa = System.Diagnostics.Stopwatch.GetTimestamp();
        var ativosPorLinha = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var tarefasEscrita = new List<Task>();
        var recentesDoCiclo = new GpsRecenteCicloCache(_cache, performance);

        foreach (var final in aceitos)
        {
            if (!ativosPorLinha.TryGetValue(final.CodigoLinha, out var set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                ativosPorLinha[final.CodigoLinha] = set;
            }
            set.Add(final.Ordem);
        }

        // ── 6. Merge sets de linha ────────────────────────────────────────────
        var leiturasSets = await Task.WhenAll(
            ativosPorLinha.Keys.Select(l => _cache.GetStringAsync(ChaveLinha(l), ct)));
        performance.RedisLeiturasIndicesRecente += ativosPorLinha.Count;

        var opcoesLinha = new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(opcoes.TtlLinhaSegundos)
        };

        var recentesPorLinha = new Dictionary<string, (string[] Ordens, Task<string?>[] Leituras)>(
            StringComparer.OrdinalIgnoreCase);
        int idx = 0;
        foreach (var linha in ativosPorLinha.Keys)
        {
            var existente = leiturasSets[idx++];
            if (!string.IsNullOrWhiteSpace(existente))
            {
                var ordensExistentes = existente
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                recentesPorLinha[linha] = (ordensExistentes,
                    ordensExistentes.Select(o => recentesDoCiclo.LerAsync(o, ct)).ToArray());
            }
        }

        foreach (var linha in ativosPorLinha.Keys)
        {
            if (recentesPorLinha.TryGetValue(linha, out var recentes))
            {
                // Todas as leituras de todas as linhas já foram enfileiradas no mesmo
                // multiplexer. A espera e a escrita permanecem na ordem original por linha.
                var valoresRecentes = await Task.WhenAll(recentes.Leituras);
                for (var i = 0; i < recentes.Ordens.Length; i++)
                    if (valoresRecentes[i] is not null)
                        ativosPorLinha[linha].Add(recentes.Ordens[i]);
            }

            tarefasEscrita.Add(_cache.SetStringAsync(
                ChaveLinha(linha),
                string.Join(',', ativosPorLinha[linha]),
                opcoesLinha, ct));
        }

        await Task.WhenAll(tarefasEscrita);

        performance.IndicesLinhaMs += (long)System.Diagnostics.Stopwatch
            .GetElapsedTime(inicioEtapa).TotalMilliseconds;
        // Same publication path on normal cycles, no GPS and age-filtered input.
        await _signalR.PublicarAsync(aceitos, ativosPorLinha, recentesDoCiclo,
            performance, GpsHub.AssinaturasAtivas, ct);

        sw.Stop();
        _logger.LogInformation(
            "Ciclo GPS: {janela} na janela → {filtrados} válidos → {novas} novas | " +
            "descartados (idade): {stale_desc} | enriq.: {enr}/{total_enr} | " +
            "sem enriq.: {sem} | stale(>60s): {stale} | {ms}ms",
            maisRecentes.Count,
            maisRecentesFiltrados.Count,
            paraProcessar.Count,
            descartadosPorIdade,
            resultadosEnriquecidos.Count(p => p.PosicaoNaRota.HasValue),
            paraEnriquecer.Count,
            semEnriquecimento.Count,
            todosProcessados.Count(p => (agora - p.Posicao.TimestampGps).TotalSeconds > 60),
            sw.ElapsedMilliseconds);

        if (falhasInfraestrutura == 0)
        {
            ConfirmarSnapshotProcessado(loteSppo);
            cicloConcluidoNormalmente = !falhaBrtSemCache;
        }
        else if (loteSppo is not null)
        {
            _logger.LogWarning(
                "Lote SPPO geracao {geracao} permanece pendente: ciclo teve falha de infraestrutura.",
                loteSppo.Geracao);
        }
        return cicloConcluidoNormalmente;
        }
        finally
        {
            sw.Stop();
            var fim = DateTimeOffset.UtcNow;
            var duracaoCiclo = System.Diagnostics.Stopwatch.GetElapsedTime(inicioCicloTimestamp);
            var totalMs = (long)duracaoCiclo.TotalMilliseconds;
            performance.CicloConcluidoNormalmente = cicloConcluidoNormalmente;
            performance.MatchingDiagnostics.Log(_logger, agora, cicloConcluidoNormalmente);
            _correlatedDiagnostics?.Report(performance.CycleId);
            performance.DelayPlanejadoMs = (long)CalcularDelayProximoCiclo(
                TimeSpan.FromSeconds(opcoes.IntervaloSegundos), duracaoCiclo,
                cicloConcluidoNormalmente, ct.IsCancellationRequested).TotalMilliseconds;
            performance.SnapshotSppoPermaneceuPendente = performance.SnapshotSppoConsumido
                && _snapshotSppo.Ler() is not null;
            var excessoMs = Math.Max(0, totalMs - performance.IntervaloConfiguradoMs);
            var etapasConhecidasMs = performance.SnapshotSppoMs + performance.FontesBrtMs
                + performance.NormalizacaoMs + performance.RedisLeituraInicialMs
                + performance.MatchingEtapaMs + performance.EtaEtapaMs
                + performance.CommitViagemEtapaMs + performance.IndicesLinhaMs
                + performance.SignalrEtapaMs;
            var outrosMs = Math.Max(0, totalMs - etapasConhecidasMs);

            _logger.LogInformation(
                "Performance GPS: inicio={inicio:o} fim={fim:o} total_ms={total_ms} " +
                "intervalo_configurado_ms={intervalo_ms} excesso_ms={excesso_ms} " +
                "ciclo_normal={ciclo_normal} delay_planejado_ms={delay_planejado_ms} " +
                "start_to_start_ms={start_to_start_ms} " +
                "brt_consultas_http={brt_consultas_http} " +
                "brt_cache_reutilizacoes={brt_cache_reutilizacoes} " +
                "brt_cache_idade_ms={brt_cache_idade_ms} " +
                "brt_resultado_consulta={brt_resultado_consulta} " +
                "snapshot_sppo_consumido={snapshot_sppo_consumido} " +
                "snapshot_sppo_pendente={snapshot_sppo_pendente} " +
                "snapshot_sppo_ms={snapshot_ms} fontes_brt_ms={fontes_ms} normalizacao_ms={normalizacao_ms} " +
                "redis_leitura_inicial_ms={redis_leitura_ms} matching_etapa_ms={matching_etapa_ms} " +
                "eta_etapa_ms={eta_etapa_ms} commit_viagem_etapa_ms={commit_viagem_ms} " +
                "indices_linha_ms={indices_ms} signalr_etapa_ms={signalr_ms} " +
                "signalr_preparacao_ms={signalr_preparacao_ms} " +
                "signalr_broadcast_espera_ms={signalr_broadcast_ms} outros_ms={outros_ms} " +
                "entrada={entrada} validas={validas} novas={novas} " +
                "enriquecimento_solicitado={enriquecimento_solicitado} enriquecidas={enriquecidas} " +
                "matching_globais={matching_globais} matching_direcionados={matching_direcionados} " +
                "matching_comandos_postgres={matching_comandos_postgres} " +
                "matching_globais_simples={matching_globais_simples} " +
                "matching_combinados={matching_combinados} " +
                "matching_continuidade_sem_segunda_query={matching_continuidade_sem_segunda_query} " +
                "matching_troca_query_antiga={matching_troca_query_antiga} " +
                "matching_combinado_global_inelegivel={matching_combinado_global_inelegivel} " +
                "matching_combinado_anterior_inelegivel={matching_combinado_anterior_inelegivel} " +
                "matching_combinado_falha={matching_combinado_falha} " +
                "matching_batch_inputs={matching_batch_inputs} " +
                "matching_batch_operations={matching_batch_operations} " +
                "matching_batch_commands_postgres={matching_batch_commands_postgres} " +
                "matching_fallback_commands_postgres={matching_fallback_commands_postgres} " +
                "matching_batch_size={matching_batch_size:F1} " +
                "matching_batch_size_max={matching_batch_size_max} " +
                "matching_batch_duration_ms={matching_batch_duration_ms:F1} " +
                "matching_batch_duration_media_ms={matching_batch_duration_media_ms:F1} " +
                "matching_batch_duration_max_ms={matching_batch_duration_max_ms:F1} " +
                "global_simple_batches={global_simple_batches} " +
                "combined_batches={combined_batches} directed_batches={directed_batches} " +
                "matching_combinado_legacy_commands={matching_combinado_legacy_commands} " +
                "matching_combinado_setbased_commands={matching_combinado_setbased_commands} " +
                "matching_batch_circuit_opened={matching_batch_circuit_opened} " +
                "matching_batch_probes={matching_batch_probes} " +
                "matching_batch_probes_sucesso={matching_batch_probes_sucesso} " +
                "matching_batch_probes_falha={matching_batch_probes_falha} " +
                "matching_batch_entradas_puladas={matching_batch_entradas_puladas} " +
                "matching_batch_comandos_evitados={matching_batch_comandos_evitados} " +
                "matching_batch_operacoes_degradadas={matching_batch_operacoes_degradadas} " +
                "matching_batch_infrastructure_failures={matching_batch_infrastructure_failures} " +
                "matching_batch_circuit_reason={matching_batch_circuit_reason} " +
                "matching_global_sem_historico={matching_global_sem_historico} " +
                "matching_global_mesmo_padrao={matching_global_mesmo_padrao} " +
                "matching_global_padrao_diferente={matching_global_padrao_diferente} " +
                "matching_direcionado_troca={matching_direcionado_troca} " +
                "matching_direcionado_continuidade_faixa={matching_direcionado_continuidade_faixa} " +
                "matching_direcionado_com_faixa={matching_direcionado_com_faixa} " +
                "matching_direcionado_sem_faixa={matching_direcionado_sem_faixa} " +
                "matching_direcionado_encontrado={matching_direcionado_encontrado} " +
                "matching_direcionado_inelegivel={matching_direcionado_inelegivel} " +
                "matching_direcionado_falha={matching_direcionado_falha} " +
                "continuidade_comparacoes={continuidade_comparacoes} " +
                "continuidade_direcionado_found={continuidade_direcionado_found} " +
                "continuidade_direcionado_inelegivel={continuidade_direcionado_inelegivel} " +
                "continuidade_direcionado_falha={continuidade_direcionado_falha} " +
                "continuidade_mesma_proxima_parada={continuidade_mesma_proxima_parada} " +
                "continuidade_proxima_parada_diferente={continuidade_proxima_parada_diferente} " +
                "continuidade_global_null_direcionado_valido={continuidade_global_null_direcionado_valido} " +
                "continuidade_global_valido_direcionado_null={continuidade_global_valido_direcionado_null} " +
                "continuidade_ambos_null={continuidade_ambos_null} " +
                "continuidade_posicao_diff_ate_0001={continuidade_posicao_diff_ate_0001} " +
                "continuidade_posicao_diff_ate_001={continuidade_posicao_diff_ate_001} " +
                "continuidade_posicao_diff_maior_001={continuidade_posicao_diff_maior_001} " +
                "continuidade_distancia_diff_ate_5m={continuidade_distancia_diff_ate_5m} " +
                "continuidade_distancia_diff_ate_20m={continuidade_distancia_diff_ate_20m} " +
                "continuidade_distancia_diff_maior_20m={continuidade_distancia_diff_maior_20m} " +
                "continuidade_bearing_comparavel={continuidade_bearing_comparavel} " +
                "continuidade_bearing_diff_ate_5={continuidade_bearing_diff_ate_5} " +
                "continuidade_bearing_diff_maior_5={continuidade_bearing_diff_maior_5} " +
                "continuidade_distancia_proxima_comparavel={continuidade_distancia_proxima_comparavel} " +
                "continuidade_distancia_proxima_diff_ate_5m={continuidade_distancia_proxima_diff_ate_5m} " +
                "continuidade_distancia_proxima_diff_ate_20m={continuidade_distancia_proxima_diff_ate_20m} " +
                "continuidade_distancia_proxima_diff_maior_20m={continuidade_distancia_proxima_diff_maior_20m} " +
                "matching_soma_ms={matching_soma_ms:F1} matching_media_ms={matching_media_ms:F1} " +
                "matching_max_ms={matching_max_ms:F1} " +
                "projecao_operacional_solicitada={projecao_operacional_solicitada} " +
                "projecao_operacional_encontrada={projecao_operacional_encontrada} " +
                "projecao_operacional_inelegivel={projecao_operacional_inelegivel} " +
                "projecao_operacional_falha={projecao_operacional_falha} " +
                "projecao_operacional_comandos={projecao_operacional_comandos} " +
                "projecao_operacional_soma_ms={projecao_operacional_soma_ms:F1} " +
                "projecao_operacional_media_ms={projecao_operacional_media_ms:F1} " +
                "eta_elegiveis={eta_elegiveis} " +
                "eta_chunks_planejados={eta_chunks} eta_requisicoes={eta_requisicoes} " +
                "eta_chunks_sucesso={eta_sucessos} eta_chunks_timeout={eta_timeouts} " +
                "eta_chunks_falha={eta_falhas} eta_cooldown_ignorado={eta_cooldown} " +
                "eta_chunks_ignorados_cooldown={eta_chunks_cooldown} " +
                "eta_requisicoes_soma_ms={eta_soma_ms:F1} eta_requisicao_max_ms={eta_max_ms:F1} " +
                "redis_leituras_iniciais={redis_leituras} " +
                "redis_leituras_indices_recente={redis_indices_leituras} " +
                "redis_indices_cache_hits={redis_indices_cache_hits} " +
                "commits_tentados={commits_tentados} commits_aceitos={commits_aceitos} " +
                "commits_rejeitados={commits_rejeitados} commits_infra={commits_infra} " +
                "commit_soma_ms={commit_soma_ms:F1} commit_media_ms={commit_media_ms:F1} " +
                "commit_max_ms={commit_max_ms:F1} " +
                "lock_operacoes={lock_operacoes} lock_tentativas={lock_tentativas} " +
                "lock_primeira_tentativa={lock_primeira} lock_com_retry={lock_com_retry} " +
                "lock_retries={lock_retries} lock_max_tentativas={lock_max_tentativas} " +
                "lock_soma_ms={lock_soma_ms:F1} lock_media_ms={lock_media_ms:F1} " +
                "lock_max_ms={lock_max_ms:F1} " +
                "serializacoes={serializacoes} serializacao_soma_ms={serializacao_soma_ms:F1} " +
                "serializacao_media_ms={serializacao_media_ms:F1} " +
                "serializacao_max_ms={serializacao_max_ms:F1} " +
                "serializacao_media_caracteres={serializacao_media_caracteres:F1} " +
                "serializacao_max_caracteres={serializacao_max_caracteres} " +
                "commit_lua_execucoes={commit_lua_execucoes} commit_lua_soma_ms={commit_lua_soma_ms:F1} " +
                "commit_lua_media_ms={commit_lua_media_ms:F1} commit_lua_max_ms={commit_lua_max_ms:F1} " +
                "unlocks={unlocks} unlocks_no_lua={unlocks_no_lua} unlock_soma_ms={unlock_soma_ms:F1} " +
                "unlock_media_ms={unlock_media_ms:F1} unlock_max_ms={unlock_max_ms:F1} " +
                "commit_residual_soma_ms={commit_residual_soma_ms:F1} " +
                "viagem_chamadas={viagem_chamadas} viagem_processadas={viagem_processadas} " +
                "viagem_concluidas={viagem_concluidas} viagem_conflitos={viagem_conflitos} " +
                "viagem_infra={viagem_infra} viagem_soma_ms={viagem_soma_ms:F1} " +
                "viagem_media_ms={viagem_media_ms:F1} viagem_max_ms={viagem_max_ms:F1} " +
                "viagem_processada_soma_ms={viagem_processada_soma_ms:F1} " +
                "viagem_processada_media_ms={viagem_processada_media_ms:F1} " +
                "viagem_processada_max_ms={viagem_processada_max_ms:F1} " +
                "viagem_pg_reads={viagem_pg_reads} viagem_pg_fallback_reads={viagem_pg_fallback_reads} " +
                "viagem_redis_context_hits={viagem_redis_context_hits} " +
                "viagem_redis_projection_preserved_newer={viagem_redis_projection_preserved_newer} " +
                "viagem_durable_writes={viagem_durable_writes} " +
                "viagem_checkpoint_writes={viagem_checkpoint_writes} " +
                "viagem_semantic_writes={viagem_semantic_writes} " +
                "viagem_skipped_durable_writes={viagem_skipped_durable_writes} " +
                "viagem_outbox_events={viagem_outbox_events} viagem_transacoes={viagem_transacoes} " +
                "viagem_advisory_locks={viagem_advisory_locks} " +
                "viagem_lotes={viagem_lotes} viagem_lote_itens={viagem_lote_itens} " +
                "viagem_lote_fallbacks={viagem_lote_fallbacks} " +
                "viagem_semantico_evento={viagem_semantico_evento} " +
                "viagem_semantico_candidato={viagem_semantico_candidato} " +
                "viagem_semantico_integridade={viagem_semantico_integridade} " +
                "viagem_semantico_estado={viagem_semantico_estado} " +
                "viagem_semantico_confirmacao={viagem_semantico_confirmacao} " +
                "viagem_semantico_outro={viagem_semantico_outro} " +
                "viagem_semaforo_espera_soma_ms={viagem_semaforo_espera_soma_ms:F1} " +
                "viagem_semaforo_espera_media_ms={viagem_semaforo_espera_media_ms:F1} " +
                "viagem_semaforo_espera_max_ms={viagem_semaforo_espera_max_ms:F1} " +
                "viagem_transacao_duracao_soma_ms={viagem_transacao_duracao_soma_ms:F1} " +
                "viagem_transacao_duracao_media_ms={viagem_transacao_duracao_media_ms:F1} " +
                "viagem_transacao_duracao_max_ms={viagem_transacao_duracao_max_ms:F1} " +
                "viagem_commit_delay_efetivo={viagem_commit_delay_efetivo} " +
                "viagem_commit_delay_sem_privilegio={viagem_commit_delay_sem_privilegio} " +
                "viagem_commit_delay_desligado_config={viagem_commit_delay_desligado_config} " +
                "catchup_passagens_total={catchup_passagens_total} " +
                "catchup_passagens_max_por_observacao={catchup_passagens_max_por_observacao} " +
                "catchup_gap_ms_max={catchup_gap_ms_max} catchup_gap_gt_180s={catchup_gap_gt_180s} " +
                "itinerary_changed_ocorrencias={itinerary_changed_ocorrencias} " +
                "linhas_publicadas={linhas_publicadas} " +
                "veiculos_enviados={veiculos_enviados}",
                performance.Inicio, fim, totalMs,
                performance.IntervaloConfiguradoMs, excessoMs,
                performance.CicloConcluidoNormalmente, performance.DelayPlanejadoMs,
                performance.StartToStartMs,
                performance.BrtConsultasHttp, performance.BrtCacheReutilizacoes,
                performance.BrtCacheIdadeMs,
                performance.BrtResultadoConsulta?.ToString() ?? "nao_realizada",
                performance.SnapshotSppoConsumido,
                performance.SnapshotSppoPermaneceuPendente,
                performance.SnapshotSppoMs, performance.FontesBrtMs, performance.NormalizacaoMs,
                performance.RedisLeituraInicialMs, performance.MatchingEtapaMs,
                performance.EtaEtapaMs, performance.CommitViagemEtapaMs,
                performance.IndicesLinhaMs, performance.SignalrEtapaMs,
                performance.SignalrPreparacaoMs, performance.SignalrBroadcastMs, outrosMs,
                performance.Entrada, performance.Validas, performance.Novas,
                performance.EnriquecimentoSolicitado, performance.Enriquecidas,
                performance.MatchingGlobais, performance.MatchingDirecionados,
                performance.MatchingComandosPostgres,
                performance.MatchingGlobaisSimples,
                performance.MatchingCombinados,
                performance.MatchingContinuidadeSemSegundaQuery,
                performance.MatchingTrocaQueryAntiga,
                performance.MatchingCombinadoGlobalInelegivel,
                performance.MatchingCombinadoAnteriorInelegivel,
                performance.MatchingCombinadoFalha,
                performance.MatchingBatchInputs,
                performance.MatchingBatchOperations,
                performance.MatchingBatchCommandsPostgres,
                performance.MatchingFallbackCommandsPostgres,
                performance.MatchingBatchSize,
                performance.MatchingBatchSizeMax,
                performance.MatchingBatchDurationMs,
                performance.MatchingBatchDurationMediaMs,
                performance.MatchingBatchDurationMaxMs,
                performance.MatchingGlobalSimpleBatches,
                performance.MatchingCombinedBatches,
                performance.MatchingDirectedBatches,
                performance.MatchingCombinadoLegacyCommands,
                performance.MatchingCombinadoSetBasedCommands,
                performance.MatchingBatchCircuitOpened,
                performance.MatchingBatchProbes,
                performance.MatchingBatchProbesSucesso,
                performance.MatchingBatchProbesFalha,
                performance.MatchingBatchEntradasPuladas,
                performance.MatchingBatchComandosEvitados,
                performance.MatchingBatchOperacoesDegradadas,
                performance.MatchingBatchInfrastructureFailures,
                performance.MatchingBatchCircuitReason,
                performance.MatchingGlobalSemHistorico,
                performance.MatchingGlobalMesmoPadrao,
                performance.MatchingGlobalPadraoVersaoDiferente,
                performance.MatchingDirecionadoTroca,
                performance.MatchingDirecionadoContinuidadeFaixa,
                performance.MatchingDirecionadoComFaixa,
                performance.MatchingDirecionadoSemFaixa,
                performance.MatchingDirecionadoEncontrado,
                performance.MatchingDirecionadoInelegivel,
                performance.MatchingDirecionadoFalha,
                performance.ContinuidadeComparacoes,
                performance.ContinuidadeDirecionadoFound,
                performance.ContinuidadeDirecionadoInelegivel,
                performance.ContinuidadeDirecionadoFalha,
                performance.ContinuidadeMesmaProximaParada,
                performance.ContinuidadeProximaParadaDiferente,
                performance.ContinuidadeGlobalNullDirecionadoValido,
                performance.ContinuidadeGlobalValidoDirecionadoNull,
                performance.ContinuidadeAmbosNull,
                performance.ContinuidadePosicaoDiffAte0001,
                performance.ContinuidadePosicaoDiffAte001,
                performance.ContinuidadePosicaoDiffMaior001,
                performance.ContinuidadeDistanciaDiffAte5m,
                performance.ContinuidadeDistanciaDiffAte20m,
                performance.ContinuidadeDistanciaDiffMaior20m,
                performance.ContinuidadeBearingComparavel,
                performance.ContinuidadeBearingDiffAte5,
                performance.ContinuidadeBearingDiffMaior5,
                performance.ContinuidadeDistanciaProximaComparavel,
                performance.ContinuidadeDistanciaProximaDiffAte5m,
                performance.ContinuidadeDistanciaProximaDiffAte20m,
                performance.ContinuidadeDistanciaProximaDiffMaior20m,
                performance.MatchingSomaMs, performance.MatchingMediaMs, performance.MatchingMaxMs,
                performance.ProjecaoOperacionalSolicitada,
                performance.ProjecaoOperacionalEncontrada,
                performance.ProjecaoOperacionalInelegivel,
                performance.ProjecaoOperacionalFalha,
                performance.ProjecaoOperacionalComandos,
                performance.ProjecaoOperacionalSomaMs,
                performance.ProjecaoOperacionalMediaMs,
                performance.EtaVeiculosElegiveis, performance.EtaChunksPlanejados,
                performance.EtaRequisicoes, performance.EtaSucessos, performance.EtaTimeouts,
                performance.EtaFalhas, performance.EtaCooldownIgnorado,
                performance.EtaChunksIgnoradosCooldown,
                performance.EtaRequisicoesSomaMs, performance.EtaRequisicaoMaxMs,
                performance.RedisLeiturasIniciais, performance.RedisLeiturasIndicesRecente,
                performance.RedisIndicesCacheHits,
                performance.CommitsTentados, performance.CommitsAceitos,
                performance.CommitsRejeitados, performance.CommitsInfra,
                performance.CommitSomaMs, performance.CommitMediaMs, performance.CommitMaxMs,
                performance.LockOperacoes, performance.LockTentativas,
                performance.LockPrimeiraTentativa, performance.LockComRetry,
                performance.LockRetries, performance.LockMaxTentativas,
                performance.LockSomaMs, performance.LockMediaMs, performance.LockMaxMs,
                performance.Serializacoes, performance.SerializacaoSomaMs,
                performance.SerializacaoMediaMs, performance.SerializacaoMaxMs,
                performance.SerializacaoMediaCaracteres, performance.SerializacaoMaxCaracteres,
                performance.CommitLuaExecucoes, performance.CommitLuaSomaMs,
                performance.CommitLuaMediaMs, performance.CommitLuaMaxMs,
                performance.Unlocks, performance.UnlocksNoLua, performance.UnlockSomaMs,
                performance.UnlockMediaMs, performance.UnlockMaxMs,
                performance.CommitResidualSomaMs,
                performance.ViagemChamadas, performance.ViagemProcessadas,
                performance.ViagemConcluidas, performance.ViagemConflitos,
                performance.ViagemInfra, performance.ViagemSomaMs,
                performance.ViagemMediaMs, performance.ViagemMaxMs,
                performance.ViagemProcessadaSomaMs, performance.ViagemProcessadaMediaMs,
                performance.ViagemProcessadaMaxMs,
                performance.ViagemPgReads, performance.ViagemPgFallbackReads,
                performance.ViagemRedisContextHits, performance.ViagemRedisProjectionPreservedNewer,
                performance.ViagemDurableWrites,
                performance.ViagemCheckpointWrites, performance.ViagemSemanticWrites,
                performance.ViagemSkippedDurableWrites, performance.ViagemOutboxEvents,
                performance.ViagemTransacoes, performance.ViagemAdvisoryLocks,
                performance.ViagemLotes, performance.ViagemLoteItens,
                performance.ViagemLoteFallbacks,
                performance.ViagemSemanticoEvento, performance.ViagemSemanticoCandidato,
                performance.ViagemSemanticoIntegridade, performance.ViagemSemanticoEstado,
                performance.ViagemSemanticoConfirmacao, performance.ViagemSemanticoOutro,
                performance.ViagemSemaforoEsperaSomaMs, performance.ViagemSemaforoEsperaMediaMs,
                performance.ViagemSemaforoEsperaMaxMs,
                performance.ViagemTransacaoDuracaoSomaMs, performance.ViagemTransacaoDuracaoMediaMs,
                performance.ViagemTransacaoDuracaoMaxMs,
                performance.ViagemCommitDelayEfetivo, performance.ViagemCommitDelaySemPrivilegio,
                performance.ViagemCommitDelayDesligadoConfig,
                performance.CatchupPassagensTotal, performance.CatchupPassagensMaxPorObservacao,
                performance.CatchupGapMsMax, performance.CatchupGapGt180s,
                performance.ItineraryChangedOcorrencias,
                performance.LinhasPublicadas, performance.VeiculosEnviados);
            performance.EmitirFunilOperacional(_logger);
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    // Aguarda o lote inteiro, limitando commit GPS e pós-processamento por veículo.
    internal async Task<(PosicaoVeiculoDto Posicao, PosicaoVeiculoCacheResultado Resultado)[]> ConfirmarLoteAsync(
        IReadOnlyList<PosicaoVeiculoDto> posicoes, TimeSpan ttlAtivo, TimeSpan ttlRecente,
        int grauParalelismo, CancellationToken ct, GpsCicloPerformance? performance = null)
    {
        var detalhadas = posicoes.Select(x => new ResultadoEnriquecimentoGps(
            x, null, ResultadoProjecaoOperacional.NaoSolicitada())).ToArray();
        return await ConfirmarLoteDetalhadoAsync(detalhadas, ttlAtivo, ttlRecente,
            grauParalelismo, ct, performance);
    }

    internal Task<ResultadoBrtPolling> ObterBrtAsync(
        GpsPollingOptions opcoes, CancellationToken ct, long? timestampAtual = null)
        // GTFS-RT already owns acquisition cadence (HTTP freshness/rate limit).
        // A second interval restarts on client cache hits and can skip the next
        // eligible poll. Keep gate serialization/fail-open and the legacy interval.
        => _brtGate.ObterAsync(_brtSource is GtfsRealtimeGpsSource
                ? TimeSpan.Zero : TimeSpan.FromSeconds(opcoes.IntervaloBrtSegundos),
            BuscarResultadoBrtAsync, ct, timestampAtual);

    // VLT é fail-open: falha dele nunca derruba o ciclo de ônibus/BRT.
    private async Task<IReadOnlyList<PosicaoVeiculoDto>> ObterVltAsync(CancellationToken ct)
    {
        if (_vltSource is null) return [];
        try
        {
            var leitura = await _vltSource.GetResultAsync(ct);
            return leitura.Observations.Select(x => GpsObservationMapper.ToPosition(x, "VLT")).ToArray();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _logger.LogWarning(ex, "Leitura VLT falhou; ciclo segue sem VLT."); return []; }
    }

    private async Task<ResultadoFonteGps> BuscarResultadoBrtAsync(CancellationToken ct)
    {
        GpsSourceReadResult leitura;
        try { leitura = await _brtSource.GetResultAsync(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { _health?.Record(TransportFeed.Brt, StatusFonteGps.Falha); throw; }
        if (!leitura.Reused) _health?.Record(TransportFeed.Brt, leitura);
        return new ResultadoFonteGps(
            leitura.Status,
            leitura.Observations.Select(x => GpsObservationMapper.ToPosition(x, "BRT")).ToArray(),
            leitura.Duration,
            leitura.FailureReason,
            leitura.SourceWatermark);
    }

    private async Task<(PosicaoVeiculoDto Posicao, PosicaoVeiculoCacheResultado Resultado)[]> ConfirmarLoteDetalhadoAsync(
        IReadOnlyList<ResultadoEnriquecimentoGps> posicoes, TimeSpan ttlAtivo, TimeSpan ttlRecente,
        int grauParalelismo, CancellationToken ct, GpsCicloPerformance? performance = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(grauParalelismo);
        using var limite = new SemaphoreSlim(grauParalelismo, grauParalelismo);
        using var performanceScope = GpsCommitPerformanceContext.Push(performance);
        return await Task.WhenAll(posicoes.Select(async enriquecimento =>
        {
            await limite.WaitAsync(ct);
            try
            {
                var resultado = await ConfirmarPosicaoAsync(
                    enriquecimento, ttlAtivo, ttlRecente, ct, performance);
                return (Posicao: enriquecimento.Posicao, Resultado: resultado);
            }
            finally
            {
                limite.Release();
            }
        }));
    }

    internal static LoteSppoSnapshot? LerSnapshotPendente(
        GpsSppoSnapshotStore snapshot) => snapshot.Ler();

    internal Task<PreparacaoEstadoCausal?> PrepararEstadoCausalSeHabilitadoAsync(
        IReadOnlyCollection<PosicaoVeiculoDto> posicoes,
        CancellationToken ct) => _correcaoTemporal?.Enabled == true
            ? PrepararEstadoCausalAsync(posicoes, ct)
            : Task.FromResult<PreparacaoEstadoCausal?>(null);

    private async Task<PreparacaoEstadoCausal?> PrepararEstadoCausalAsync(
        IReadOnlyCollection<PosicaoVeiculoDto> posicoes,
        CancellationToken ct) => await _correcaoTemporal!.PrepararAsync(posicoes, ct);

    internal void ProduzirShadowSeHabilitado(IReadOnlyCollection<PosicaoVeiculoDto> aceitos,
        IReadOnlyDictionary<string, CandidatoEstadoCausal> estadosAceitos)
    {
        if (_shadowIngress is null || _shadowOptions is null) return;
        CorrecaoTemporalPosicaoOptions opcoes;
        try { opcoes = _shadowOptions.CurrentValue; }
        catch (Exception)
        {
            _logger.LogDebug("Shadow GPS: configuração indisponível; ciclo operacional preservado.");
            return;
        }
        if (!opcoes.Enabled || !opcoes.ShadowEnabled) return;

        var falhas = 0;
        var descartados = 0;
        foreach (var posicao in aceitos)
        {
            try
            {
                if (!estadosAceitos.TryGetValue(posicao.Ordem, out var candidato)
                    || !ReferenceEquals(candidato.OpcoesEfetivas, opcoes)
                    || !CorrespondeAoBAceito(candidato.Observacao, posicao))
                    continue;
                if (!ShadowPosicaoContrato.Selecionar(candidato.Observacao.ObservacaoId,
                    opcoes.ShadowSamplingPercent)) continue;
                var origem = ShadowPosicaoFactory.Criar(candidato.Observacao, candidato.Estado, opcoes);
                if (!_shadowIngress.TryOffer(origem)) descartados++;
            }
            catch (Exception)
            {
                falhas++;
            }
        }
        if (falhas > 0 || descartados > 0)
            _logger.LogDebug("Shadow GPS: {Falhas} falhas isoladas e {Descartados} descartes no ciclo.",
                falhas, descartados);
    }

    private static bool CorrespondeAoBAceito(ObservacaoPosicaoTemporal observacao,
        PosicaoVeiculoDto posicao) =>
        observacao.TimestampGps == posicao.TimestampGps
        && observacao.Ordem == posicao.Ordem
        && observacao.CodigoLinha == posicao.CodigoLinha
        && observacao.Modal == (posicao.ModalFonte ?? string.Empty)
        && observacao.Provedor == (posicao.ProvedorFonte ?? string.Empty)
        && observacao.PadraoVersaoId == posicao.PadraoVersaoId
        && observacao.PosicaoOriginal == posicao.PosicaoNaRota
        && observacao.ComprimentoRotaMetros == posicao.ComprimentoRotaMetros
        && observacao.VelocidadeInstantaneaKmh == posicao.Velocidade
        && observacao.VelocidadeMediaLegacyKmh == posicao.VelocidadeMedia;

    private void ConfirmarSnapshotProcessado(LoteSppoSnapshot? lote)
    {
        if (lote is not null && !_snapshotSppo.Confirmar(lote.Geracao))
            _logger.LogWarning(
                "ACK SPPO ignorado para geracao {geracao}; o lote pendente nao correspondia ao ACK.",
                lote.Geracao);
    }

    // Falhas da viagem não alteram o aceite/publicação do GPS.
    internal async Task<PosicaoVeiculoCacheResultado> ConfirmarPosicaoAsync(
        PosicaoVeiculoDto posicao, TimeSpan ttlAtivo, TimeSpan ttlRecente, CancellationToken ct,
        GpsCicloPerformance? performance = null) => await ConfirmarPosicaoAsync(
            new ResultadoEnriquecimentoGps(
                posicao, null, ResultadoProjecaoOperacional.NaoSolicitada()),
            ttlAtivo, ttlRecente, ct, performance);

    internal async Task<PosicaoVeiculoCacheResultado> ConfirmarPosicaoAsync(
        ResultadoEnriquecimentoGps enriquecimento, TimeSpan ttlAtivo, TimeSpan ttlRecente,
        CancellationToken ct, GpsCicloPerformance? performance = null)
    {
        using var diagnostico = GpsCommitPerformanceContext.PushDiagnostic(performance, retry: false);
        var posicao = enriquecimento.Posicao;
        var matchingIndisponivel = enriquecimento.Diagnostico?.StatusGlobal == StatusBuscaPadrao.InfrastructureFailure
            || enriquecimento.Diagnostico?.StatusDirecionado == StatusBuscaPadrao.InfrastructureFailure;
        if (_retryOperacional is not null)
            await _retryOperacional.RecuperarVeiculoAsync(posicao.Ordem, ct);
        var inicioCommit = System.Diagnostics.Stopwatch.GetTimestamp();
        var resultado = await _posicaoCache.TentarAtualizarAsync(
            posicao.Ordem, posicao, posicao.TimestampGps, ttlAtivo, ttlRecente, ct);
        performance?.RegistrarCommit(resultado.Status,
            System.Diagnostics.Stopwatch.GetElapsedTime(inicioCommit));
        if (resultado.Aceito)
        {
            if (_correlatedDiagnostics?.Active == true)
                _correlatedDiagnostics.BrtAccepted(posicao, ttlAtivo);
            performance?.RegistrarPredecessor(posicao);
            performance?.RegistrarViagemChamada();
            var inicioViagem = System.Diagnostics.Stopwatch.GetTimestamp();
            ViagemObservadaResultado? viagem;
            if (_retryOperacional is not null && await _retryOperacional.TemPendenciaAsync(posicao.Ordem, ct))
            {
                // Mapa aceito; não ultrapassar observação operacional anterior em backoff/lease.
                if (posicao.PadraoVersaoId is not null || matchingIndisponivel)
                    await _retryOperacional.RegistrarAsync(posicao, enriquecimento.PredecessorFisico,
                        enriquecimento.ContextoOperacional, ct, aguardandoAnterior: true);
                viagem = null;
                performance?.RegistrarResultadoOperacional(null, ResultadoFunilOperacional.NaoProcessadoPendencia);
            }
            else
            {
                viagem = await _viagemObservada.AtualizarAsync(enriquecimento, ct);
                if (_retryOperacional is not null && (viagem?.Status is
                    ViagemObservadaStatus.InfrastructureFailure or ViagemObservadaStatus.Conflict
                    || (viagem is null && matchingIndisponivel)))
                    await _retryOperacional.RegistrarAsync(posicao, enriquecimento.PredecessorFisico,
                        enriquecimento.ContextoOperacional, ct);
            }
            performance?.RegistrarViagem(viagem,
                System.Diagnostics.Stopwatch.GetElapsedTime(inicioViagem));
            // Hot path estritamente não bloqueante: nenhuma conexão/query PostgreSQL ETA.
            _etaV2Shadow?.TryRecord(enriquecimento, viagem);
            // Auxiliary bounded TryWrite only, after accepted GPS and operational decision.
            // Never let Shadow exceptions change polling/CAS/passages/public ETA.
            try { _historicalEtaShadow?.TryCapture(enriquecimento, viagem); } catch { }
            if (_telemetriaMl is not null)
            {
                var coletar = true;
                _telemetriaMlMetrics?.RegistrarSamplingCandidate();
                try
                {
                    coletar = _telemetriaMlSampling?.ShouldCollect(posicao, DateTimeOffset.UtcNow) ?? true;
                }
                catch (Exception ex)
                {
                    coletar = true;
                    _telemetriaMlMetrics?.RegistrarSamplingFailOpen();
                    LogSamplingFailOpenRateLimited(ex);
                }

                if (coletar)
                {
                    _telemetriaMlMetrics?.RegistrarSamplingSelected();
                    try
                    {
                        var evento = EventoTelemetriaMlFactory.Criar(posicao, viagem, DateTimeOffset.UtcNow);
                        _telemetriaMl.TentarPublicar(evento);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex,
                            "Falha ao produzir telemetria ML de {ordem}; GPS e viagem permanecem aceitos.",
                            posicao.Ordem);
                    }
                }
                else
                {
                    _telemetriaMlMetrics?.RegistrarSamplingSkipped();
                }
            }
        }

        return resultado;
    }

    private void LogSamplingFailOpenRateLimited(Exception ex)
    {
        var minute = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60;
        if (Interlocked.Exchange(ref _ultimoErroSamplingLogUnixMinute, minute) == minute) return;
        _logger.LogWarning(ex,
            "Falha na amostragem da Telemetria ML; fail-open ativo e coleta integral preservada.");
    }

    private static PosicaoVeiculoDto MontarComHistorico(
        PosicaoVeiculoDto nova, PosicaoVeiculoDto? anterior) => nova with
        {
            LatitudeAnterior = anterior?.Latitude,
            LongitudeAnterior = anterior?.Longitude,
            TimestampAnterior = anterior?.TimestampGps,
            //Bearing = anterior?.Bearing,
            Status = StatusVeiculo.Ativo,
        };

    private async Task RegistrarDiagnosticosEstruturaisAsync(
        IReadOnlyList<PosicaoVeiculoDto> posicoes, CancellationToken ct)
    {
        if (_structuralHintResolver is null || _structuralHintMetrics is null) return;
        foreach (var posicao in posicoes)
        {
            var observation = posicao.ObservacaoEstrutural;
            if (observation is null) continue;
            try
            {
                var hints = await _structuralHintResolver.ResolveAsync(observation, ct);
                _structuralHintMetrics.Record(
                    GpsStructuralHintShadowEvaluator.Compare(
                        observation, hints, posicao, posicao.ModalFonte));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _structuralHintMetrics.RecordFailure();
                _logger.LogDebug(ex,
                    "Falha fail-open ao resolver hints estruturais GPS; matching operacional preservado.");
            }
        }
    }

    private async Task LimparVeiculosDeLinhasAntigasAsync(
        List<(string Ordem, string LinhaAntiga)> trocas,
        GpsPollingOptions opcoes,
        CancellationToken ct,
        GpsCicloPerformance performance)
    {
        var porLinha = trocas.GroupBy(t => t.LinhaAntiga, StringComparer.OrdinalIgnoreCase);

        foreach (var grupo in porLinha)
        {
            var chave = ChaveLinha(grupo.Key);
            performance.RedisLeiturasIndicesRecente++;
            var raw = await _cache.GetStringAsync(chave, ct);
            if (string.IsNullOrWhiteSpace(raw)) continue;

            var ordens = new HashSet<string>(
                raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                StringComparer.OrdinalIgnoreCase);

            foreach (var (ordem, _) in grupo)
                ordens.Remove(ordem);

            if (ordens.Count == 0)
                await _cache.RemoveAsync(chave, ct);
            else
                await _cache.SetStringAsync(chave, string.Join(',', ordens),
                    new DistributedCacheEntryOptions
                    {
                        AbsoluteExpirationRelativeToNow =
                            TimeSpan.FromSeconds(opcoes.TtlLinhaSegundos)
                    }, ct);
        }
    }

    // ── Chaves Redis ──────────────────────────────────────────────────────────

    public static string ChaveVeiculoAtivo(string ordem) => $"veiculo:{ordem}:ativo";
    public static string ChaveVeiculoRecente(string ordem) => $"veiculo:{ordem}:recente";
    public static string ChaveVeiculo(string ordem) => ChaveVeiculoAtivo(ordem);
    public static string ChaveLinha(string codigoLinha) => $"linha:{codigoLinha}:veiculos";
}
