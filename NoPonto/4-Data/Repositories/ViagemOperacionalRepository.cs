using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NoPonto.Application.GPS;
using NoPonto.Data.Interfaces;
using Npgsql;
using StackExchange.Redis;

namespace NoPonto.Data.Repositories;

/// <summary>PostgreSQL e a autoridade; Redis recebe somente uma projecao descartavel.</summary>
public sealed partial class ViagemOperacionalRepository(IConnectionMultiplexer redis, NpgsqlDataSource source,
    IOptions<GpsPollingOptions> options,
    ILogger<ViagemOperacionalRepository> logger,
    GpsCorrelatedDiagnostics? correlatedDiagnostics = null) : IViagemObservadaRepository
{
    public const string Stream = "noponto:viagem:eventos";
    public async Task<ContextoOperacional?> LerDuravelParaRetryAsync(string ordem, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        var durable = await LerDuravelAsync(connection, null, ordem, false, ct);
        return durable is null ? new([], null, null) : Contexto(durable);
    }
    internal static readonly TimeSpan ProjectionTtl = TimeSpan.FromHours(24);
    internal string StreamKey { get; init; } = Stream;
    internal Func<Task>? BeforeDurableProjectionAsync { get; init; }
    internal Func<Task>? AfterDurableStateWriteAsync { get; init; }
    internal Func<Task>? AfterDurableOutboxWriteAsync { get; init; }
    internal Func<DateTimeOffset> UtcNow { get; init; } = () => DateTimeOffset.UtcNow;
    private long _nextRedisWarningAt;
    private int _suppressedRedisWarnings;
    private const long RedisWarningWindowMs = 60_000;
    // Singleton: o teto vale para o processo inteiro, incluindo retry
    // operacional. Só a seção da transação espera aqui; decisão, leitura e
    // projeção Redis seguem no paralelismo normal do ciclo.
    private readonly SemaphoreSlim _transacoesDuraveis = new(
        GroupCommitViagemPolicy.MaxTransacoes(options.Value), GroupCommitViagemPolicy.MaxTransacoes(options.Value));
    private int _groupCommitSemPrivilegioAvisado;

    public Task<ViagemObservadaResultado> TentarAtualizarAsync(string ordem, Guid padraoVersaoId,
        DateTimeOffset timestampGps, double posicaoNaRota, CancellationToken ct) =>
        Task.FromResult(new ViagemObservadaResultado(ViagemObservadaStatus.InvalidState));

    public async Task<ContextoOperacional?> LerContextoAsync(string ordem, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ordem)) return null;
        var performance = GpsCommitPerformanceContext.Current;
        ContextoOperacional? circularCache = null;
        try
        {
            var values = (RedisResult[]?)await redis.GetDatabase().ScriptEvaluateAsync(
                ViagemOperacionalRedisScript.Read, [ViagemObservadaRepository.ChaveVeiculoViagem(ordem)]);
            if (values is { Length: > 0 })
            {
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                for (var i = 0; i < values.Length; i += 2)
                    map[(string)values[i]!] = (string)values[i + 1]!;
                if (long.TryParse(map.GetValueOrDefault(ViagemOperacionalRedisScript.DurableVersion),
                        NumberStyles.None, CultureInfo.InvariantCulture, out var version)
                    && version > 0
                    && long.TryParse(map.GetValueOrDefault(ViagemOperacionalRedisScript.DurableCheckpoint),
                        NumberStyles.None, CultureInfo.InvariantCulture, out var checkpointTicks))
                {
                    var state = ViagemOperacionalCodec.Decode(ViagemOperacionalCodec.Names
                        .ToDictionary(n => n, n => map[n]), ordem);
                    performance?.RegistrarViagemRedisContextHit();
                    if (state.Observada.Topologia != "CIRCULAR")
                        return new(["postgres", version.ToString(CultureInfo.InvariantCulture)],
                        state.Observada, state, version,
                        new DateTimeOffset(checkpointTicks, TimeSpan.Zero));
                    circularCache = new(["postgres", version.ToString(CultureInfo.InvariantCulture)],
                        state.Observada, state, version,new DateTimeOffset(checkpointTicks,TimeSpan.Zero));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogDebug(ex, "Contexto Redis de {ordem} inválido ou indisponível; usando PostgreSQL.", ordem);
        }

        performance?.RegistrarViagemPgFallbackRead();
        await using var connection = await source.OpenConnectionAsync(ct);
        performance?.RegistrarViagemPgRead();
        var durable = await LerDuravelAsync(connection, null, ordem, false, ct);
        if (durable is null) return new([], null, null);
        // Integridade SEMPRE vem da autoridade. Preservar snapshots quentes de viagens
        // confiáveis somente na mesma versão, sem substituir evidência física durável.
        if (ViagemOperacionalRegra.IdentidadeConfiavel(durable.Estado)
            && circularCache?.Estado is { } cached && circularCache.VersaoDuravel == durable.Versao
            && cached.Observada.ViagemId == durable.Estado.Observada.ViagemId
            && cached.Observada.PadraoVersaoId == durable.Estado.Observada.PadraoVersaoId
            && cached.Observada.TimestampUltimaAtualizacao >= durable.Estado.Observada.TimestampUltimaAtualizacao)
        {
            cached = cached with { Integridade = durable.Estado.Integridade };
            cached.Integridade?.Validar(cached);
            return circularCache with { Estado = cached, Observada = cached.Observada };
        }
        await ProjetarRedisAsync(ordem, durable.Estado, [], durable.Versao, durable.AtualizadoEmUtc, ct);
        return Contexto(durable);
    }

    public Task<ViagemObservadaResultado> TentarAtualizarAsync(PosicaoVeiculoDto gps, CancellationToken ct) =>
        TentarAtualizarInternoAsync(gps, null, ResultadoProjecaoOperacional.NaoSolicitada(), false, ct);

    public Task<ViagemObservadaResultado> TentarAtualizarAsync(PosicaoVeiculoDto gps,
        ContextoOperacional? contexto, ResultadoProjecaoOperacional projecao, CancellationToken ct) =>
        TentarAtualizarInternoAsync(gps, contexto, projecao, true, ct);

    private async Task<ViagemObservadaResultado> TentarAtualizarInternoAsync(
        PosicaoVeiculoDto gps, ContextoOperacional? contexto,
        ResultadoProjecaoOperacional projecao, bool snapshotFornecido, CancellationToken ct)
    {
        var semMatching = gps.PadraoVersaoId is null || gps.PosicaoNaRota is null;
        var itinerary = gps.PadraoVersaoId.GetValueOrDefault();
        var p = gps.PosicaoNaRota.GetValueOrDefault();
        if (string.IsNullOrWhiteSpace(gps.Ordem)
            || !GpsLeituraValidator.CoordenadaValida(gps.Latitude, gps.Longitude)
            || !GpsLeituraValidator.TimestampValido(gps.TimestampGps, DateTimeOffset.UtcNow, out _)
            || (semMatching ? !options.Value.MudancaOperacionalHabilitada
                : itinerary == Guid.Empty || !double.IsFinite(p) || p is < 0 or > 1
                    || string.IsNullOrWhiteSpace(gps.CodigoLinha)))
            return new(ViagemObservadaStatus.InvalidState);

        try
        {
            if (!snapshotFornecido)
            {
                contexto = await LerContextoAsync(gps.Ordem, ct);
                snapshotFornecido = true;
            }
            if (snapshotFornecido && contexto is null)
                return new(ViagemObservadaStatus.Conflict);
            var previous = contexto?.Estado;
            var observed = previous?.Observada;
            if (observed is not null && gps.TimestampGps <= observed.TimestampUltimaAtualizacao)
                return new(ViagemObservadaStatus.RejectedOlderOrEqual, observed);

            EstruturaViagem? estruturaObservacional = null;
            var estruturaObservacionalConsultada = false;
            var cancelandoCandidata = false;
            DecisaoViagem? decisionMudanca = null;
            TransicaoParadas? baselineMudanca = null;
            var protegida = previous is not null && !ViagemOperacionalRegra.IdentidadeConfiavel(previous);
            if (options.Value.MudancaOperacionalHabilitada && previous?.Candidato is not null
                && projecao.Status == StatusProjecaoOperacional.FalhaInfraestrutura)
                return new(ViagemObservadaStatus.InfrastructureFailure, observed);
            if (semMatching)
            {
                if (protegida || previous?.Candidato is null
                    || previous.Estado is not (EstadoViagem.Ativa or EstadoViagem.PossivelFim))
                    return new(ViagemObservadaStatus.ItineraryChanged, observed);
                // GPS válido sem matching é uma barreira de evidência, não um baseline.
                var avaliacao = ViagemOperacionalRegra.AvaliarMudancaSeHabilitada(options.Value, previous, null, gps)!;
                decisionMudanca = ViagemOperacionalRegra.AplicarAvaliacaoMudanca(previous, avaliacao, gps);
            }
            else if (!protegida && options.Value.MudancaOperacionalHabilitada
                && previous?.Estado is EstadoViagem.Ativa or EstadoViagem.PossivelFim)
            {
                await using var leituraMudanca = await source.OpenConnectionAsync(ct);
                estruturaObservacional = await EstruturaAsync(leituraMudanca, null, gps, ct);
                // SentidoInequivoco só é consumido com candidato aberto ou
                // operação divergente; continuidade simples não paga PostGIS.
                if (estruturaObservacional is not null && (previous.Candidato is not null
                    || estruturaObservacional.LinhaId != previous.LinhaId
                    || estruturaObservacional.SentidoId != previous.SentidoId
                    || estruturaObservacional.PadraoOperacionalId != previous.Observada.PadraoOperacionalId
                    || estruturaObservacional.Topologia != previous.Observada.Topologia))
                    estruturaObservacional = await GarantirSentidoInequivocoAsync(
                        leituraMudanca, estruturaObservacional, gps, ct);
                estruturaObservacionalConsultada = true;
                var avaliacao = ViagemOperacionalRegra.AvaliarMudancaSeHabilitada(
                    options.Value, previous, estruturaObservacional, gps)!;
                cancelandoCandidata = avaliacao.Status == StatusMudancaOperacional.CandidatoCancelado;
                if (avaliacao.Status == StatusMudancaOperacional.MudancaConfirmada)
                {
                    baselineMudanca = await OcorrenciaParadaRepository.BuscarTransicaoNaConexaoAsync(
                        leituraMudanca, null, itinerary, p, p, Guid.Empty, 0, true, ct,
                        estruturaObservacional!.Topologia, 0);
                    if (baselineMudanca.Status != ViagemObservadaStatus.Updated)
                        return new(baselineMudanca.Status);
                }
                decisionMudanca = ViagemOperacionalRegra.AplicarAvaliacaoMudanca(previous, avaliacao,
                    gps, baselineMudanca, baselineMudanca is null ? Guid.Empty : Guid.NewGuid());
                // Rejeições que preservam evidência (ex.: infraestrutura) não viram baseline.
                if (decisionMudanca is null && previous.Candidato is not null
                    && avaliacao.Status == StatusMudancaOperacional.EvidenciaRejeitadaOuInsuficiente)
                {
                    correlatedDiagnostics?.Rejection(GpsCorrelatedReason.ChangeEvidenceInsufficientWithCandidate,
                        gps, previous, projecao);
                    return new(ViagemObservadaStatus.ItineraryChanged, observed);
                }
            }

            var gpsOperacional = gps;
            var usandoProjecao = false;
            var divergente = previous?.Estado is EstadoViagem.Ativa or EstadoViagem.PossivelFim
                && observed!.PadraoVersaoId != itinerary;
            if (!protegida && decisionMudanca is null && divergente && projecao.Status != StatusProjecaoOperacional.NaoSolicitada)
            {
                if (projecao.Status == StatusProjecaoOperacional.FalhaInfraestrutura)
                {
                    correlatedDiagnostics?.Rejection(GpsCorrelatedReason.ProjectionInfrastructureFailure, gps, previous!, projecao);
                    return new(ViagemObservadaStatus.InfrastructureFailure, observed);
                }
                if (projecao.Status != StatusProjecaoOperacional.Encontrada
                    || projecao.Projecao is not { } op || op.PadraoVersaoId != observed!.PadraoVersaoId
                    || !double.IsFinite(op.PosicaoNaRota) || op.PosicaoNaRota is < 0 or > 1
                    || op.PosicaoNaRota < observed.PosicaoNaRotaConfirmada
                    || !double.IsFinite(op.ComprimentoRotaMetros) || op.ComprimentoRotaMetros <= 0)
                {
                    if (correlatedDiagnostics?.Active == true)
                        correlatedDiagnostics.Rejection(GpsCorrelatedDiagnostics.ProjectionRejection(observed!, projecao),
                            gps, previous!, projecao);
                    return Divergencia(observed!);
                }
                gpsOperacional = gps with { CodigoLinha = previous!.CodigoLinha,
                    PadraoVersaoId = previous.Observada.PadraoVersaoId, PosicaoNaRota = op.PosicaoNaRota,
                    PadraoOperacionalId = previous.Observada.PadraoOperacionalId,
                    ComprimentoRotaMetros = op.ComprimentoRotaMetros };
                itinerary = op.PadraoVersaoId; p = op.PosicaoNaRota; usandoProjecao = true;
                GpsCommitPerformanceContext.DiagnosticCurrent?.RegistrarFunil(ContadorFunilOperacional.ProjecaoPinadaAdotada);
            }
            if (!protegida && decisionMudanca is null && previous?.Estado == EstadoViagem.Ativa && observed!.PadraoVersaoId != itinerary)
            {
                correlatedDiagnostics?.Rejection(GpsCorrelatedReason.VersionDivergentProjectionNotRequested, gps, previous!, projecao);
                return Divergencia(observed);
            }

            await using var connection = await source.OpenConnectionAsync(ct);
            TransicaoParadas transition;
            bool baseline;
            DecisaoViagem decision;
            if (decisionMudanca is not null)
            {
                decision = decisionMudanca;
                baseline = true;
                transition = baselineMudanca ?? new(ViagemObservadaStatus.Updated,
                    previous!.Observada.UltimaOcorrenciaParadaPadraoId, previous.Observada.UltimaParadaOrdem, []);
            }
            else
            {
                var continuidadeCircularPendente = previous is not null
                    && ViagemOperacionalRegra.ExigeRevalidacaoCircular(previous, options.Value);
                EstruturaViagem? structure;
                if (usandoProjecao && previous is not null)
                    structure = new(previous.Observada.PadraoVersaoId, previous.LinhaId,
                        previous.SentidoId, previous.CodigoLinha, true,
                        previous.Observada.PadraoOperacionalId, previous.Observada.Topologia);
                else if (estruturaObservacionalConsultada)
                {
                    // Same observation/coordinates/version already proved above; no cross-cycle cache.
                    // The operational projection branch keeps its distinct structure semantics.
                    structure = estruturaObservacional;
                }
                else
                    structure = await EstruturaAsync(connection, null, gpsOperacional, ct);
                if (structure is null) return new(ViagemObservadaStatus.InvalidSequence);
                // Decidir só consome SentidoInequivoco em circular
                // (âncora/integridade) e após finalizada (candidato).
                if (structure.Topologia == "CIRCULAR"
                    || previous?.Estado == EstadoViagem.Finalizada)
                    structure = await GarantirSentidoInequivocoAsync(
                        connection, structure, gpsOperacional, ct);
                baseline = previous is null || previous.Estado == EstadoViagem.Finalizada
                    || previous.Observada.PadraoVersaoId != itinerary
                    || protegida
                    || continuidadeCircularPendente
                    || (previous.Candidato is not null && (options.Value.MudancaOperacionalHabilitada
                        || previous.Observada.Topologia == "CIRCULAR"));
                var posicaoInicialTransicao = protegida || (baseline && continuidadeCircularPendente
                        && previous!.Observada.Topologia == "CIRCULAR") ? p
                        : PosicaoInicialTransicao(previous, itinerary, p, baseline,
                            options.Value.MudancaOperacionalHabilitada);
                transition = await OcorrenciaParadaRepository.BuscarTransicaoNaConexaoAsync(connection, null,
                    itinerary, posicaoInicialTransicao, p,
                    baseline ? Guid.Empty : previous!.Observada.UltimaOcorrenciaParadaPadraoId,
                    baseline ? 0 : previous!.Observada.UltimaParadaOrdem, baseline, ct,
                    structure.Topologia, previous is null || previous.Estado == EstadoViagem.Finalizada
                        || previous.Observada.PadraoVersaoId != itinerary ? 0 : previous.Observada.Volta);
                if (transition.Status != ViagemObservadaStatus.Updated) return new(transition.Status);
                if (cancelandoCandidata && baseline
                    && previous!.Observada.Topologia == "LINEAR" && structure.Topologia == "LINEAR"
                    && previous.Observada.PadraoVersaoId == itinerary
                    && transition.UltimaOrdem < previous.Observada.UltimaParadaOrdem)
                {
                    // Mesma execução: adotar o GPS atual não reabre ocorrências incorporadas.
                    // A consulta normal com p == p valida o cursor antigo e resolve o próximo
                    // alvo sem cruzamentos; baselines de uma nova execução não passam aqui.
                    transition = await OcorrenciaParadaRepository.BuscarTransicaoNaConexaoAsync(connection, null,
                        itinerary, p, p, previous.Observada.UltimaOcorrenciaParadaPadraoId,
                        previous.Observada.UltimaParadaOrdem, false, ct, structure.Topologia,
                        previous.Observada.Volta);
                    if (transition.Status != ViagemObservadaStatus.Updated) return new(transition.Status);
                }
                var provaCircular = previous?.Observada.Topologia == "CIRCULAR"
                    && (protegida || continuidadeCircularPendente)
                    ? await BuscarProvaCircularAsync(connection, previous, structure, gpsOperacional, ct) : null;
                decision = ViagemOperacionalRegra.Decidir(previous, structure, gpsOperacional,
                    transition, Guid.NewGuid(), adocaoLegado: options.Value.MudancaOperacionalHabilitada
                        && (previous?.Candidato is not null || continuidadeCircularPendente), provaCircular: provaCircular, opcoes: options.Value);
                correlatedDiagnostics?.Transition(gps, previous, structure, transition, posicaoInicialTransicao, p, baseline, decision);
                if (previous is not null && transition.Ultrapassadas.Count > 0)
                    GpsCommitPerformanceContext.Current?.RegistrarCatchupPassagens(
                        transition.Ultrapassadas.Count,
                        gpsOperacional.TimestampGps - previous.Observada.TimestampUltimaAtualizacao);
            }
            // Flag false não cria âncoras novas em viagens antigas confiáveis. Uma proteção
            // já existente ou recém-necessária por candidato antigo jamais é removida.
            if (!options.Value.MudancaOperacionalHabilitada && previous?.Integridade is null
                && decision.Estado.Integridade?.Continuidade == ContinuidadeCircular.Confiavel)
                decision = decision with { Estado = decision.Estado with { Integridade = null } };
            foreach (var evento in decision.Eventos) EventoViagemValidator.Validar(evento);
            var checkpointSeconds = options.Value.CheckpointViagemSegundos;
            var checkpointInterval = checkpointSeconds <= 0
                ? TimeSpan.Zero : TimeSpan.FromSeconds(checkpointSeconds);
            var motivo = decisionMudanca is not null || protegida ? MotivoPersistenciaViagem.Semantica
                : PersistenciaViagemOperacional.DevePersistirDuravelmente(previous,
                decision.Estado, decision.Eventos, contexto?.UltimoCheckpointUtc,
                UtcNow(), checkpointInterval);
            if (gps.ExigirPersistenciaDuravel && motivo == MotivoPersistenciaViagem.Nenhum)
                motivo = MotivoPersistenciaViagem.Checkpoint;
            if (motivo == MotivoPersistenciaViagem.Nenhum)
            {
                try
                {
                    var hot = await TentarProjetarQuenteAsync(gps.Ordem, previous!, decision.Estado,
                        VersaoContexto(contexto), ct);
                    if (!hot)
                    {
                        var atual = await LerContextoAsync(gps.Ordem, ct);
                        return atual?.Observada is { } observadaAtual
                            && gps.TimestampGps <= observadaAtual.TimestampUltimaAtualizacao
                            ? new(ViagemObservadaStatus.RejectedOlderOrEqual, observadaAtual)
                            : new(ViagemObservadaStatus.Conflict, atual?.Observada ?? previous!.Observada);
                    }
                    GpsCommitPerformanceContext.Current?.RegistrarViagemDurableWriteSkipped();
                    return new(ViagemObservadaStatus.Updated, decision.Estado.Observada)
                    {
                        EstadoOperacional = decision.Estado,
                        OcorrenciasUltrapassadas = [], ProximaOcorrenciaOperacional = transition.Proxima
                    };
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    LogRedisUnavailable(ex,
                        "Redis quente indisponível; persistindo checkpoints conservadores.");
                    motivo = MotivoPersistenciaViagem.Checkpoint;
                }
            }

            EstadoDuravel? durable;
            long nextVersion;
            // Breakdown observacional: espera na fila do semáforo separada
            // da duração segurando o semáforo (transação + fsync).
            var esperaInicio = Stopwatch.GetTimestamp();
            await _transacoesDuraveis.WaitAsync(ct);
            GpsCommitPerformanceContext.Current?.RegistrarViagemSemaforoEspera(
                Stopwatch.GetElapsedTime(esperaInicio));
            var transacaoInicio = Stopwatch.GetTimestamp();
            try
            {
            await using var transaction = await connection.BeginTransactionAsync(
                System.Data.IsolationLevel.ReadCommitted, ct);
            GpsCommitPerformanceContext.Current?.RegistrarViagemTransacao();
            GpsCommitPerformanceContext.Current?.RegistrarViagemCommitDelay(
                await ConfigurarGroupCommitAsync(connection, transaction, ct));
            // Lock por veiculo cobre inclusive a primeira insercao, sem lock global.
            await using (var advisory = new NpgsqlCommand(
                "SELECT pg_advisory_xact_lock(hashtextextended(@ordem, 0))", connection, transaction))
            {
                advisory.Parameters.AddWithValue("ordem", gps.Ordem);
                await advisory.ExecuteNonQueryAsync(ct);
                GpsCommitPerformanceContext.Current?.RegistrarViagemAdvisoryLock();
            }

            durable = await LerDuravelAsync(connection, transaction, gps.Ordem, true, ct);
            GpsCommitPerformanceContext.Current?.RegistrarViagemPgRead();
            if (snapshotFornecido && VersaoContexto(contexto) != (durable?.Versao ?? 0))
                return durable?.Estado.Observada is { } atualDuravel
                    && gps.TimestampGps <= atualDuravel.TimestampUltimaAtualizacao
                    ? new(ViagemObservadaStatus.RejectedOlderOrEqual, atualDuravel)
                    : new(ViagemObservadaStatus.Conflict, durable?.Estado.Observada ?? contexto?.Observada);
            if (previous?.Integridade != durable?.Estado.Integridade)
                return new(ViagemObservadaStatus.Conflict,durable?.Estado.Observada);
            var encoded = ViagemOperacionalCodec.Encode(decision.Estado);
            decision.Estado.Integridade?.Validar(decision.Estado);
            _ = ViagemOperacionalCodec.Decode(ViagemOperacionalCodec.Names.Zip(encoded)
                .ToDictionary(x => x.First, x => x.Second), gps.Ordem);
            foreach (var evento in decision.Eventos) EventoViagemValidator.Validar(evento);
            nextVersion = (durable?.Versao ?? 0) + 1;
            await GravarEstadoAsync(connection, transaction, gps.Ordem, encoded, nextVersion,
                decision.Estado.Integridade, ct);
            if (AfterDurableStateWriteAsync is not null)
                await AfterDurableStateWriteAsync();
            await InserirOutboxAsync(connection, transaction, decision.Eventos, ct);
            if (AfterDurableOutboxWriteAsync is not null)
                await AfterDurableOutboxWriteAsync();
            await transaction.CommitAsync(ct);
            }
            finally
            {
                GpsCommitPerformanceContext.Current?.RegistrarViagemTransacaoDuracao(
                    Stopwatch.GetElapsedTime(transacaoInicio));
                _transacoesDuraveis.Release();
            }
            GpsCommitPerformanceContext.DiagnosticCurrent?.RegistrarEventosCommit(decision.Eventos);
            if (decision.Estado.Integridade?.Continuidade == ContinuidadeCircular.Ambigua
                && previous?.Integridade?.Continuidade != ContinuidadeCircular.Ambigua)
                logger.LogWarning("Viagem circular {viagem} de {ordem} protegida: {motivo}.",
                    decision.Estado.Observada.ViagemId, gps.Ordem, decision.Estado.Integridade.Motivo);
            else if (previous?.Integridade?.Continuidade == ContinuidadeCircular.Ambigua
                && ViagemOperacionalRegra.IdentidadeConfiavel(decision.Estado))
                logger.LogInformation("Continuidade de {ordem} recuperada: execução {anterior} -> {atual}, volta {volta}.",
                    gps.Ordem,previous.Observada.ViagemId,decision.Estado.Observada.ViagemId,decision.Estado.Observada.Volta);
            var checkpointUtc = UtcNow();
            GpsCommitPerformanceContext.Current?.RegistrarViagemDurableWrite(
                motivo == MotivoPersistenciaViagem.Checkpoint, decision.Eventos.Count,
                motivo == MotivoPersistenciaViagem.Semantica
                    ? PersistenciaViagemOperacional.ClassificarSemantico(
                        previous, decision.Estado, decision.Eventos)
                    : null);
            if (BeforeDurableProjectionAsync is not null)
                await BeforeDurableProjectionAsync();
            await ProjetarRedisAsync(gps.Ordem, decision.Estado, decision.Eventos,
                nextVersion, checkpointUtc, ct);
            var status = durable is null ? ViagemObservadaStatus.Created : ViagemObservadaStatus.Updated;
            return new(status, decision.Estado.Observada)
            {
                PersistidoDuravelmente = true,
                EstadoOperacional = decision.Estado,
                OcorrenciasUltrapassadas = status == ViagemObservadaStatus.Updated && !baseline
                    && previous?.Estado != EstadoViagem.Finalizada ? transition.Ultrapassadas : [],
                ProximaOcorrenciaOperacional = transition.Proxima,
            };
        }
        catch (FormatException ex)
        {
            logger.LogWarning(ex, "Estado operacional invalido de {ordem}; nenhuma alteracao.", gps.Ordem);
            return new(ViagemObservadaStatus.InvalidState);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Falha na transacao duravel de viagem/outbox de {ordem}.", gps.Ordem);
            return new(ViagemObservadaStatus.InfrastructureFailure);
        }
    }

    internal static double PosicaoInicialTransicao(ViagemOperacionalState? anterior,
        Guid versao, double atual, bool baseline, bool mudancaHabilitada) =>
        anterior is null || anterior.Observada.PadraoVersaoId != versao
            // Nova execucao apos o fim: nao herdar o corte espacial da viagem anterior.
            || (baseline && anterior.Estado == EstadoViagem.Finalizada)
            || (baseline && mudancaHabilitada && anterior.Candidato is not null)
            ? atual : anterior.Observada.PosicaoNaRotaConfirmada;

    private static ContextoOperacional Contexto(EstadoDuravel durable) => new(
        ["postgres", durable.Versao.ToString(CultureInfo.InvariantCulture)],
        durable.Estado.Observada, durable.Estado, durable.Versao, durable.AtualizadoEmUtc);

    private static long VersaoContexto(ContextoOperacional? contexto) =>
        contexto?.SnapshotCas.Count == 2 && contexto.SnapshotCas[0] == "postgres"
        && long.TryParse(contexto.SnapshotCas[1], NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? version : 0;

    private static async Task<EstadoDuravel?> LerDuravelAsync(NpgsqlConnection connection,
        NpgsqlTransaction? transaction, string ordem, bool forUpdate, CancellationToken ct)
    {
        var sql = "SELECT \"Estado\"::text, \"Versao\", \"AtualizadoEmUtc\", \"IntegridadeCircular\"::text FROM \"ViagensOperacionais\" WHERE \"OrdemVeiculo\"=@ordem"
            + (forUpdate ? " FOR UPDATE" : "");
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("ordem", ordem);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        var values = JsonSerializer.Deserialize<string[]>(reader.GetString(0))
            ?? throw new FormatException("Estado duravel vazio.");
        if (values.Length != ViagemOperacionalCodec.Names.Length)
            throw new FormatException("Versao desconhecida do estado duravel.");
        var state = ViagemOperacionalCodec.Decode(ViagemOperacionalCodec.Names.Take(values.Length).Zip(values)
            .ToDictionary(x => x.First, x => x.Second), ordem);
        if (!reader.IsDBNull(3))
        {
            state = state with { Integridade = JsonSerializer.Deserialize<IntegridadeCircular>(reader.GetString(3))
                ?? throw new FormatException("Integridade circular vazia.") };
            state.Integridade.Validar(state);
        }
        return new(state, reader.GetInt64(1), reader.GetFieldValue<DateTimeOffset>(2));
    }

    private static async Task GravarEstadoAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string ordem, string[] state, long version, IntegridadeCircular? integridade, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO "ViagensOperacionais" ("OrdemVeiculo","Estado","Versao","AtualizadoEmUtc","IntegridadeCircular")
            VALUES (@ordem,@estado::jsonb,@versao,now(),@integridade::jsonb)
            ON CONFLICT ("OrdemVeiculo") DO UPDATE SET
                "Estado"=EXCLUDED."Estado", "Versao"=EXCLUDED."Versao", "AtualizadoEmUtc"=EXCLUDED."AtualizadoEmUtc",
                "IntegridadeCircular"=EXCLUDED."IntegridadeCircular"
            """, connection, transaction);
        command.Parameters.AddWithValue("ordem", ordem);
        command.Parameters.AddWithValue("estado", JsonSerializer.Serialize(state));
        command.Parameters.AddWithValue("versao", version);
        command.Parameters.Add(new NpgsqlParameter("integridade", NpgsqlTypes.NpgsqlDbType.Text)
            { Value = integridade is null ? DBNull.Value : JsonSerializer.Serialize(integridade) });
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task InserirOutboxAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        IReadOnlyList<EventoViagem> eventos, CancellationToken ct)
    {
        if (eventos.Count == 0) return;
        await using var batch = new NpgsqlBatch(connection, transaction);
        foreach (var evento in eventos)
        {
            var payload = JsonSerializer.Serialize(evento);
            var command = new NpgsqlBatchCommand("""
                INSERT INTO "OutboxViagens" ("EventId","Tipo","Payload","CriadoEmUtc","Tentativas")
                VALUES (@id,@tipo,@payload::jsonb,now(),0)
                ON CONFLICT ("EventId") DO UPDATE SET "EventId"=EXCLUDED."EventId"
                RETURNING "Payload" = @payload::jsonb
                """);
            command.Parameters.AddWithValue("id", evento.EventId);
            command.Parameters.AddWithValue("tipo", evento.Tipo);
            command.Parameters.AddWithValue("payload", payload);
            batch.BatchCommands.Add(command);
        }
        await using var reader = await batch.ExecuteReaderAsync(ct);
        for (var i = 0; i < eventos.Count; i++)
        {
            if (!await reader.ReadAsync(ct) || !reader.GetBoolean(0))
                throw new EventoViagemPayloadConflictException(eventos[i].EventId, ["payload"], false);
            if (i + 1 < eventos.Count && !await reader.NextResultAsync(ct))
                throw new InvalidOperationException("Resultado incompleto do batch de Outbox.");
        }
    }

    // Group commit só nesta transação: synchronous_commit continua on
    // (durabilidade igual), o líder do flush espera alguns ms para outros
    // COMMITs compartilharem o mesmo fsync. commit_delay exige privilégio
    // SET/superuser; sem ele, savepoint desfaz só a tentativa e a transação
    // segue normal, nunca falha por causa do ajuste.
    private async Task<EstadoCommitDelayViagem> ConfigurarGroupCommitAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, CancellationToken ct)
    {
        var delay = GroupCommitViagemPolicy.CommitDelayMicrossegundos(options.Value);
        if (delay <= 0) return EstadoCommitDelayViagem.DesligadoConfig;
        await using (var savepoint = new NpgsqlCommand(
            "SAVEPOINT group_commit_viagem", connection, transaction))
            await savepoint.ExecuteNonQueryAsync(ct);
        try
        {
            await using var command = new NpgsqlCommand(
                GroupCommitViagemPolicy.Sql, connection, transaction);
            command.Parameters.AddWithValue("delay", delay.ToString(CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("siblings",
                GroupCommitViagemPolicy.CommitSiblings(options.Value).ToString(CultureInfo.InvariantCulture));
            await command.ExecuteNonQueryAsync(ct);
            await using var release = new NpgsqlCommand(
                "RELEASE SAVEPOINT group_commit_viagem", connection, transaction);
            await release.ExecuteNonQueryAsync(ct);
            return EstadoCommitDelayViagem.Efetivo;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            await using var rollback = new NpgsqlCommand(
                "ROLLBACK TO SAVEPOINT group_commit_viagem", connection, transaction);
            await rollback.ExecuteNonQueryAsync(ct);
            if (Interlocked.Exchange(ref _groupCommitSemPrivilegioAvisado, 1) == 0)
                logger.LogWarning(
                    "Sem privilegio SET em commit_delay; group commit desligado, transacao duravel segue normal.");
            return EstadoCommitDelayViagem.SemPrivilegio;
        }
    }

    private async Task ProjetarRedisAsync(string ordem, ViagemOperacionalState state,
        IReadOnlyList<EventoViagem> events, long version, DateTimeOffset checkpointUtc, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var db = redis.GetDatabase();
            RedisKey key = ViagemObservadaRepository.ChaveVeiculoViagem(ordem);
            var encoded = ViagemOperacionalCodec.Encode(state);
            var args = encoded.Select(x => (RedisValue)x).Append(version).Append(
                ViagemOperacionalCodec.Tick(checkpointUtc)).Append((long)ProjectionTtl.TotalSeconds).ToArray();
            var projection = (long)await db.ScriptEvaluateAsync(
                ViagemOperacionalRedisScript.ProjectDurable, [key], args);
            if (projection is 3 or 4)
                GpsCommitPerformanceContext.Current?.RegistrarViagemRedisProjectionPreservedNewer();
            if (projection is not (2 or 3 or 4))
                throw new InvalidOperationException($"Projeção Redis rejeitada ({projection}).");
            // Espelho temporario e bounded para diagnostico/compatibilidade; nenhum consumidor
            // funcional depende dele e a fonte duravel e sempre o outbox PostgreSQL.
            var streamWrites = events.Select(e => db.StreamAddAsync(StreamKey,
                Fields(e).Select(x => new NameValueEntry(x.Key, x.Value)).ToArray(),
                maxLength: 10_000, useApproximateMaxLength: true)).ToArray();
            await Task.WhenAll(streamWrites).WaitAsync(ct);
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            logger.LogDebug(ex,
                "Projecao Redis cancelada depois do commit duravel da viagem de {ordem}.", ordem);
        }
        catch (Exception ex)
        {
            LogRedisUnavailable(ex,
                "Projecao Redis indisponivel; PostgreSQL permanece autoritativo.");
        }
    }

    private void LogRedisUnavailable(Exception exception, string message)
    {
        var now = Environment.TickCount64;
        var next = Volatile.Read(ref _nextRedisWarningAt);
        if (now < next || Interlocked.CompareExchange(ref _nextRedisWarningAt,
                now + RedisWarningWindowMs, next) != next)
        {
            Interlocked.Increment(ref _suppressedRedisWarnings);
            return;
        }
        var suppressed = Interlocked.Exchange(ref _suppressedRedisWarnings, 0);
        logger.LogWarning(exception,
            "{message} Ocorrencias suprimidas desde o ultimo aviso: {suppressed}.", message, suppressed);
    }

    private static ViagemObservadaResultado Divergencia(ViagemObservadaState observed) =>
        new(ViagemObservadaStatus.ItineraryChanged, observed);

    internal static Dictionary<string, string> Fields(EventoViagem evento)
    {
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(evento));
        return json.RootElement.EnumerateObject().Where(p => p.Value.ValueKind != JsonValueKind.Null)
            .ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.String
                ? p.Value.GetString()! : p.Value.GetRawText());
    }

    // Estrutura estática por versão imutável; SentidoInequivoco depende
    // de posição/bearing e das versões atuais dos outros sentidos, por
    // isso fica fora do cache e só é calculado quando consumido.
    private static readonly CachePadraoVersao<EstruturaViagem> CacheEstruturas = new();

    private async Task<EstruturaViagem?> EstruturaAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        PosicaoVeiculoDto gps, CancellationToken ct)
    {
        var versao = gps.PadraoVersaoId!.Value;
        if (CacheEstruturas.TentarObter(versao, out var cacheada)
            && cacheada.CodigoLinha == gps.CodigoLinha)
            return cacheada;
        GpsCommitPerformanceContext.Current?.RegistrarViagemPgRead();
        const string sql = """
            SELECT v."Id", s."LinhaId", s."Id", l."Codigo", p."Id", v."Topologia"
            FROM "PadroesVersoes" v
            JOIN "PadroesOperacionais" p ON p."Id" = v."PadraoOperacionalId"
            JOIN "Sentidos" s ON s."Id" = p."SentidoId"
            JOIN "Linhas" l ON l."Id" = s."LinhaId"
            WHERE v."Id" = @id AND l."Codigo" = @codigo
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", versao);
        command.Parameters.AddWithValue("codigo", gps.CodigoLinha);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        var estrutura = new EstruturaViagem(reader.GetGuid(0), reader.GetGuid(1),
            reader.GetGuid(2), reader.GetString(3), false, reader.GetGuid(4),
            reader.GetString(5)) { SentidoInequivocoCalculado = false };
        CacheEstruturas.Guardar(versao, estrutura);
        return estrutura;
    }

    private async Task<EstruturaViagem> GarantirSentidoInequivocoAsync(
        NpgsqlConnection connection, EstruturaViagem estrutura, PosicaoVeiculoDto gps,
        CancellationToken ct)
    {
        if (estrutura.SentidoInequivocoCalculado) return estrutura;
        var temBearing = gps.Bearing is { } b && double.IsFinite(b) && b is >= 0 and < 360;
        if (!temBearing)
            return estrutura with { SentidoInequivoco = false, SentidoInequivocoCalculado = true };
        GpsCommitPerformanceContext.Current?.RegistrarViagemPgRead();
        const string sql = """
            WITH candidatos AS (
                SELECT DISTINCT s."Id" FROM "PadroesVersoes" v
                JOIN "PadroesOperacionais" p ON p."VersaoAtualId" = v."Id"
                JOIN "Sentidos" s ON s."Id" = p."SentidoId" AND s."LinhaId" = @linha
                CROSS JOIN LATERAL (SELECT ST_LineLocatePoint(v."Geometria", ST_SetSRID(ST_MakePoint(@lon,@lat),4326)) AS p) local
                WHERE ST_DWithin(v."Geometria"::geography, ST_SetSRID(ST_MakePoint(@lon,@lat),4326)::geography,@dist)
                AND abs(mod((degrees(ST_Azimuth(
                    ST_LineInterpolatePoint(v."Geometria",greatest(0,least(1,local.p-0.025)))::geography,
                    ST_LineInterpolatePoint(v."Geometria",greatest(0,least(1,local.p+0.025)))::geography)) - @bearing + 540)::numeric,360)-180) < 80
            ) SELECT (SELECT count(*) FROM candidatos) = 1
                AND EXISTS (SELECT 1 FROM candidatos WHERE "Id" = @sentido)
            """;
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("linha", estrutura.LinhaId);
        command.Parameters.AddWithValue("sentido", estrutura.SentidoId);
        command.Parameters.AddWithValue("lat", gps.Latitude);
        command.Parameters.AddWithValue("lon", gps.Longitude);
        command.Parameters.AddWithValue("dist", options.Value.DistanciaMaximaRotaMetros);
        command.Parameters.AddWithValue("bearing", gps.Bearing!.Value);
        var inequivoco = await command.ExecuteScalarAsync(ct) is true;
        return estrutura with { SentidoInequivoco = inequivoco, SentidoInequivocoCalculado = true };
    }

    private async Task<bool> TentarProjetarQuenteAsync(string ordem, ViagemOperacionalState previous,
        ViagemOperacionalState next, long version, CancellationToken ct)
    {
        var result = (int)await redis.GetDatabase().ScriptEvaluateAsync(
            ViagemOperacionalRedisScript.CommitHot,
            [ViagemObservadaRepository.ChaveVeiculoViagem(ordem)],
            [JsonSerializer.Serialize(ViagemOperacionalCodec.Encode(previous)),
                JsonSerializer.Serialize(ViagemOperacionalCodec.Encode(next)),
                version.ToString(CultureInfo.InvariantCulture),
                ((long)ProjectionTtl.TotalSeconds).ToString(CultureInfo.InvariantCulture)]);
        return result == (int)ViagemObservadaStatus.Updated;
    }

    private sealed record EstadoDuravel(ViagemOperacionalState Estado, long Versao,
        DateTimeOffset AtualizadoEmUtc);
}

internal static class GroupCommitViagemPolicy
{
    // set_config(..., true) = SET LOCAL: vale só nesta transação e não
    // vaza para a conexão devolvida ao pool. synchronous_commit=on explícito
    // para o ajuste nunca virar commit assíncrono por configuração herdada.
    internal const string Sql =
        "SELECT set_config('synchronous_commit', 'on', true), " +
        "set_config('commit_siblings', @siblings, true), " +
        "set_config('commit_delay', @delay, true)";

    internal static int MaxTransacoes(GpsPollingOptions options) =>
        Math.Clamp(options.MaxTransacoesDuraveisViagem, 1, 8);

    internal static int CommitDelayMicrossegundos(GpsPollingOptions options) =>
        Math.Clamp(options.CommitDelayViagemMicrossegundos, 0, 50_000);

    internal static int CommitSiblings(GpsPollingOptions options) =>
        Math.Clamp(options.CommitSiblingsViagem, 1, 20);
}
