using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NoPonto.Application.GPS;
using Npgsql;

namespace NoPonto.Data.Repositories;

// Batch writer da escrita duravel de viagem. Snapshot grande gerava uma
// transacao/fsync por veiculo (1.024 transacoes, commit de 40s medido em
// 2026-12-30). Aqui escritas ja decididas de varios veiculos compartilham
// uma transacao: advisory locks em ordem fixa, FOR UPDATE com ANY, CAS de
// versao por veiculo, upsert multi-linha e insert multi-linha na outbox,
// um commit por lote. Conflito de versao/integridade de um veiculo nao
// derruba o lote: ele sai e refaz o caminho individual com contexto novo.
// Falha da transacao do lote tambem cai para o individual por veiculo,
// com os mesmos EventIds (outbox barra payload divergente), sem perda.
public sealed partial class ViagemOperacionalRepository
{
    private sealed record EscritaDuravelPreparada(
        PosicaoVeiculoDto Gps, ContextoOperacional? Contexto, bool SnapshotFornecido,
        ViagemOperacionalState? Previous, DecisaoViagem Decision,
        TransicaoParadas Transition, bool Baseline, MotivoPersistenciaViagem Motivo,
        string[] Encoded, GpsCicloPerformance? Performance,
        GpsCicloPerformance? DiagnosticPerformance);

    private sealed record ResultadoGravacao(
        EstadoDuravel? Durable, long NextVersion, ViagemObservadaResultado? Conflito);

    private sealed class ItemLoteViagem(EscritaDuravelPreparada preparada, CancellationToken ct)
    {
        public EscritaDuravelPreparada Preparada { get; } = preparada;
        public CancellationToken Ct { get; } = ct;
        public long EnfileiradoEm { get; } = Stopwatch.GetTimestamp();
        public TaskCompletionSource<ViagemObservadaResultado> Conclusao { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private async Task<ViagemObservadaResultado> EnfileirarLoteAsync(
        EscritaDuravelPreparada preparada, CancellationToken ct)
    {
        var item = new ItemLoteViagem(preparada, ct);
        List<ItemLoteViagem>? lote = null;
        var agendar = false;
        lock (_loteLock)
        {
            _lotePendente.Add(item);
            if (_lotePendente.Count >= BatchViagemPolicy.Tamanho(options.Value))
                lote = RetirarLoteLocked();
            else if (!_loteFlushAgendado)
            {
                _loteFlushAgendado = true;
                agendar = true;
            }
        }
        if (lote is not null)
            _ = Task.Run(() => FlushLoteAsync(lote));
        else if (agendar)
            _ = Task.Run(FlushAgendadoAsync);
        return await item.Conclusao.Task.WaitAsync(ct);
    }

    private List<ItemLoteViagem> RetirarLoteLocked()
    {
        var quantidade = Math.Min(_lotePendente.Count,
            BatchViagemPolicy.Tamanho(options.Value));
        var lote = _lotePendente.Take(quantidade).ToList();
        _lotePendente.RemoveRange(0, quantidade);
        _loteFlushAgendado = _lotePendente.Count > 0;
        return lote;
    }

    private async Task FlushAgendadoAsync()
    {
        var janela = BatchViagemPolicy.JanelaMs(options.Value);
        if (janela > 0) await Task.Delay(janela);
        List<ItemLoteViagem> lote;
        bool resto;
        lock (_loteLock)
        {
            lote = RetirarLoteLocked();
            resto = _lotePendente.Count > 0;
        }
        if (resto) _ = Task.Run(FlushAgendadoAsync);
        await FlushLoteAsync(lote);
    }

    private async Task FlushLoteAsync(List<ItemLoteViagem> itens)
    {
        var ativos = new List<ItemLoteViagem>();
        foreach (var item in itens)
        {
            if (item.Ct.IsCancellationRequested)
                item.Conclusao.TrySetCanceled(item.Ct);
            else
                ativos.Add(item);
        }
        if (ativos.Count == 0) return;
        var (lote, duplicados) = BatchViagemPolicy.OrdenarSemDuplicados(
            ativos, item => item.Preparada.Gps.Ordem);
        try
        {
            var conflitos = await GravarLoteAsync(lote);
            foreach (var item in conflitos.Concat(duplicados))
                await FallbackIndividualAsync(item);
        }
        catch (Exception ex)
        {
            // Transacao do lote falhou e nada foi confirmado para estes
            // veiculos: cada um refaz individual com a mesma decisao e os
            // mesmos EventIds. Se o commit do lote tiver chegado ao banco
            // apesar do erro, o CAS individual devolve conflito e a outbox
            // ja guarda os eventos, sem duplicar passagem.
            logger.LogWarning(ex,
                "Lote duravel de viagem com {itens} veiculos falhou; fallback individual.",
                lote.Count);
            foreach (var item in lote.Concat(duplicados))
            {
                if (item.Conclusao.Task.IsCompleted) continue;
                item.Preparada.Performance?.RegistrarViagemLoteFallback();
                await FallbackPreparadaAsync(item);
            }
        }
    }

    // Conflito de CAS/integridade: decisao estava velha, refaz do zero com
    // contexto novo pelo caminho individual.
    private async Task FallbackIndividualAsync(ItemLoteViagem item)
    {
        item.Preparada.Performance?.RegistrarViagemLoteFallback();
        try
        {
            var resultado = await TentarAtualizarInternoAsync(item.Preparada.Gps, null,
                ResultadoProjecaoOperacional.NaoSolicitada(), false, item.Ct,
                forcarIndividual: true);
            item.Conclusao.TrySetResult(resultado);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Fallback individual de viagem de {ordem} falhou.",
                item.Preparada.Gps.Ordem);
            item.Conclusao.TrySetResult(new(ViagemObservadaStatus.InfrastructureFailure));
        }
    }

    // Falha de infraestrutura do lote: mesma decisao, transacao propria.
    private async Task FallbackPreparadaAsync(ItemLoteViagem item)
    {
        try
        {
            await using var connection = await source.OpenConnectionAsync(item.Ct);
            var gravacao = await GravarIndividualAsync(connection, item.Preparada, item.Ct);
            var resultado = gravacao.Conflito is { } conflito
                ? conflito
                : await PosCommitAsync(item.Preparada, gravacao.Durable,
                    gravacao.NextVersion, item.Ct);
            item.Conclusao.TrySetResult(resultado);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Fallback individual de viagem de {ordem} falhou.",
                item.Preparada.Gps.Ordem);
            item.Conclusao.TrySetResult(new(ViagemObservadaStatus.InfrastructureFailure));
        }
    }

    private async Task<List<ItemLoteViagem>> GravarLoteAsync(List<ItemLoteViagem> lote)
    {
        var conflitos = new List<ItemLoteViagem>();
        var validos = new List<(ItemLoteViagem Item, EstadoDuravel? Durable, long NextVersion)>();
        await _transacoesDuraveis.WaitAsync();
        var transacaoInicio = Stopwatch.GetTimestamp();
        try
        {
            foreach (var item in lote)
                item.Preparada.Performance?.RegistrarViagemSemaforoEspera(
                    Stopwatch.GetElapsedTime(item.EnfileiradoEm));
            await using var connection = await source.OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync(
                System.Data.IsolationLevel.ReadCommitted);
            var performance = lote[0].Preparada.Performance;
            performance?.RegistrarViagemTransacao();
            performance?.RegistrarViagemCommitDelay(
                await ConfigurarGroupCommitAsync(connection, transaction, default));
            var ordens = lote.Select(item => item.Preparada.Gps.Ordem).ToArray();
            // Locks em ordem fixa de ordem: dois lotes nunca esperam um
            // pelo outro em ordem inversa.
            await using (var advisory = new NpgsqlCommand("""
                SELECT count(*) FROM (
                    SELECT pg_advisory_xact_lock(hashtextextended(ordem, 0))
                    FROM unnest(@ordens::text[]) AS ordem ORDER BY ordem) locks
                """, connection, transaction))
            {
                advisory.Parameters.AddWithValue("ordens", ordens);
                await advisory.ExecuteScalarAsync();
            }
            foreach (var item in lote)
                item.Preparada.Performance?.RegistrarViagemAdvisoryLock();
            var duraveis = await LerDuraveisLoteAsync(connection, transaction, ordens);
            performance?.RegistrarViagemPgRead();
            foreach (var item in lote)
            {
                var preparada = item.Preparada;
                duraveis.TryGetValue(preparada.Gps.Ordem, out var durable);
                if ((preparada.SnapshotFornecido
                        && VersaoContexto(preparada.Contexto) != (durable?.Versao ?? 0))
                    || preparada.Previous?.Integridade != durable?.Estado.Integridade)
                    conflitos.Add(item);
                else
                    validos.Add((item, durable, (durable?.Versao ?? 0) + 1));
            }
            if (validos.Count > 0)
            {
                await GravarEstadosLoteAsync(connection, transaction, validos);
                await InserirOutboxAsync(connection, transaction,
                    validos.SelectMany(v => v.Item.Preparada.Decision.Eventos).ToList(),
                    default);
                await transaction.CommitAsync();
                performance?.RegistrarViagemLote(validos.Count);
            }
            else
            {
                await transaction.RollbackAsync();
            }
        }
        finally
        {
            lote[0].Preparada.Performance?.RegistrarViagemTransacaoDuracao(
                Stopwatch.GetElapsedTime(transacaoInicio));
            _transacoesDuraveis.Release();
        }
        // Projecao Redis somente depois do commit do lote.
        await Task.WhenAll(validos.Select(async valido =>
        {
            try
            {
                var resultado = await PosCommitAsync(valido.Item.Preparada,
                    valido.Durable, valido.NextVersion, valido.Item.Ct);
                valido.Item.Conclusao.TrySetResult(resultado);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Pos-commit de viagem de {ordem} falhou.",
                    valido.Item.Preparada.Gps.Ordem);
                valido.Item.Conclusao.TrySetResult(
                    new(ViagemObservadaStatus.InfrastructureFailure));
            }
        }));
        return conflitos;
    }

    private async Task<Dictionary<string, EstadoDuravel>> LerDuraveisLoteAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, string[] ordens)
    {
        var resultado = new Dictionary<string, EstadoDuravel>(StringComparer.Ordinal);
        await using var command = new NpgsqlCommand("""
            SELECT "OrdemVeiculo", "Estado"::text, "Versao", "AtualizadoEmUtc",
                "IntegridadeCircular"::text
            FROM "ViagensOperacionais"
            WHERE "OrdemVeiculo" = ANY(@ordens::text[])
            ORDER BY "OrdemVeiculo" FOR UPDATE
            """, connection, transaction);
        command.Parameters.AddWithValue("ordens", ordens);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            resultado[reader.GetString(0)] = ParseDuravel(reader, reader.GetString(0), 1);
        return resultado;
    }

    private static async Task GravarEstadosLoteAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        List<(ItemLoteViagem Item, EstadoDuravel? Durable, long NextVersion)> validos)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO "ViagensOperacionais"
                ("OrdemVeiculo","Estado","Versao","AtualizadoEmUtc","IntegridadeCircular")
            SELECT ordem, estado::jsonb, versao, now(), integridade::jsonb
            FROM unnest(@ordens::text[], @estados::text[], @versoes::bigint[],
                @integridades::text[]) AS t(ordem, estado, versao, integridade)
            ON CONFLICT ("OrdemVeiculo") DO UPDATE SET
                "Estado"=EXCLUDED."Estado", "Versao"=EXCLUDED."Versao",
                "AtualizadoEmUtc"=EXCLUDED."AtualizadoEmUtc",
                "IntegridadeCircular"=EXCLUDED."IntegridadeCircular"
            """, connection, transaction);
        command.Parameters.AddWithValue("ordens",
            validos.Select(v => v.Item.Preparada.Gps.Ordem).ToArray());
        command.Parameters.AddWithValue("estados",
            validos.Select(v => JsonSerializer.Serialize(v.Item.Preparada.Encoded)).ToArray());
        command.Parameters.AddWithValue("versoes",
            validos.Select(v => v.NextVersion).ToArray());
        command.Parameters.AddWithValue("integridades",
            validos.Select(v => v.Item.Preparada.Decision.Estado.Integridade is { } integridade
                ? JsonSerializer.Serialize(integridade) : (string?)null).ToArray());
        await command.ExecuteNonQueryAsync();
    }

    private async Task<ResultadoGravacao> GravarIndividualAsync(
        NpgsqlConnection connection, EscritaDuravelPreparada preparada, CancellationToken ct)
    {
        var gps = preparada.Gps;
        var esperaInicio = Stopwatch.GetTimestamp();
        await _transacoesDuraveis.WaitAsync(ct);
        preparada.Performance?.RegistrarViagemSemaforoEspera(
            Stopwatch.GetElapsedTime(esperaInicio));
        var transacaoInicio = Stopwatch.GetTimestamp();
        try
        {
            await using var transaction = await connection.BeginTransactionAsync(
                System.Data.IsolationLevel.ReadCommitted, ct);
            preparada.Performance?.RegistrarViagemTransacao();
            preparada.Performance?.RegistrarViagemCommitDelay(
                await ConfigurarGroupCommitAsync(connection, transaction, ct));
            await using (var advisory = new NpgsqlCommand(
                "SELECT pg_advisory_xact_lock(hashtextextended(@ordem, 0))",
                connection, transaction))
            {
                advisory.Parameters.AddWithValue("ordem", gps.Ordem);
                await advisory.ExecuteNonQueryAsync(ct);
                preparada.Performance?.RegistrarViagemAdvisoryLock();
            }
            var durable = await LerDuravelAsync(connection, transaction, gps.Ordem, true, ct);
            preparada.Performance?.RegistrarViagemPgRead();
            if (preparada.SnapshotFornecido
                && VersaoContexto(preparada.Contexto) != (durable?.Versao ?? 0))
                return new(durable, 0, durable?.Estado.Observada is { } atualDuravel
                    && gps.TimestampGps <= atualDuravel.TimestampUltimaAtualizacao
                    ? new(ViagemObservadaStatus.RejectedOlderOrEqual, atualDuravel)
                    : new(ViagemObservadaStatus.Conflict,
                        durable?.Estado.Observada ?? preparada.Contexto?.Observada));
            if (preparada.Previous?.Integridade != durable?.Estado.Integridade)
                return new(durable, 0,
                    new(ViagemObservadaStatus.Conflict, durable?.Estado.Observada));
            var nextVersion = (durable?.Versao ?? 0) + 1;
            await GravarEstadoAsync(connection, transaction, gps.Ordem, preparada.Encoded,
                nextVersion, preparada.Decision.Estado.Integridade, ct);
            if (AfterDurableStateWriteAsync is not null)
                await AfterDurableStateWriteAsync();
            await InserirOutboxAsync(connection, transaction, preparada.Decision.Eventos, ct);
            if (AfterDurableOutboxWriteAsync is not null)
                await AfterDurableOutboxWriteAsync();
            await transaction.CommitAsync(ct);
            return new(durable, nextVersion, null);
        }
        finally
        {
            preparada.Performance?.RegistrarViagemTransacaoDuracao(
                Stopwatch.GetElapsedTime(transacaoInicio));
            _transacoesDuraveis.Release();
        }
    }

    private async Task<ViagemObservadaResultado> PosCommitAsync(
        EscritaDuravelPreparada preparada, EstadoDuravel? durable, long nextVersion,
        CancellationToken ct)
    {
        var gps = preparada.Gps;
        var decision = preparada.Decision;
        var previous = preparada.Previous;
        preparada.DiagnosticPerformance?.RegistrarEventosCommit(decision.Eventos);
        if (decision.Estado.Integridade?.Continuidade == ContinuidadeCircular.Ambigua
            && previous?.Integridade?.Continuidade != ContinuidadeCircular.Ambigua)
            logger.LogWarning("Viagem circular {viagem} de {ordem} protegida: {motivo}.",
                decision.Estado.Observada.ViagemId, gps.Ordem,
                decision.Estado.Integridade.Motivo);
        else if (previous?.Integridade?.Continuidade == ContinuidadeCircular.Ambigua
            && ViagemOperacionalRegra.IdentidadeConfiavel(decision.Estado))
            logger.LogInformation(
                "Continuidade de {ordem} recuperada: execução {anterior} -> {atual}, volta {volta}.",
                gps.Ordem, previous.Observada.ViagemId,
                decision.Estado.Observada.ViagemId, decision.Estado.Observada.Volta);
        var checkpointUtc = UtcNow();
        preparada.Performance?.RegistrarViagemDurableWrite(
            preparada.Motivo == MotivoPersistenciaViagem.Checkpoint, decision.Eventos.Count,
            preparada.Motivo == MotivoPersistenciaViagem.Semantica
                ? PersistenciaViagemOperacional.ClassificarSemantico(
                    previous, decision.Estado, decision.Eventos)
                : null);
        if (BeforeDurableProjectionAsync is not null)
            await BeforeDurableProjectionAsync();
        await ProjetarRedisAsync(gps.Ordem, decision.Estado, decision.Eventos,
            nextVersion, checkpointUtc, ct);
        var status = durable is null
            ? ViagemObservadaStatus.Created : ViagemObservadaStatus.Updated;
        return new(status, decision.Estado.Observada)
        {
            PersistidoDuravelmente = true,
            EstadoOperacional = decision.Estado,
            OcorrenciasUltrapassadas = status == ViagemObservadaStatus.Updated
                && !preparada.Baseline && previous?.Estado != EstadoViagem.Finalizada
                ? preparada.Transition.Ultrapassadas : [],
            ProximaOcorrenciaOperacional = preparada.Transition.Proxima,
        };
    }
}

internal static class BatchViagemPolicy
{
    internal static bool Habilitado(GpsPollingOptions options) =>
        options.BatchViagemHabilitado && Tamanho(options) > 1;

    internal static int Tamanho(GpsPollingOptions options) =>
        Math.Clamp(options.TamanhoLoteViagem, 1, 100);

    internal static int JanelaMs(GpsPollingOptions options) =>
        Math.Clamp(options.JanelaLoteViagemMs, 0, 200);

    // Ordem fixa de lock e um item por veiculo no lote; repetido do mesmo
    // veiculo refaz individual depois, nunca disputa consigo no lote.
    internal static (List<T> Lote, List<T> Duplicados) OrdenarSemDuplicados<T>(
        IEnumerable<T> itens, Func<T, string> ordem)
    {
        var lote = new List<T>();
        var duplicados = new List<T>();
        var vistos = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in itens.OrderBy(ordem, StringComparer.Ordinal))
        {
            if (vistos.Add(ordem(item))) lote.Add(item);
            else duplicados.Add(item);
        }
        return (lote, duplicados);
    }
}
