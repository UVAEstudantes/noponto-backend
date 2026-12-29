using System.Globalization;
using NoPonto.Application.GPS;
using Npgsql;

namespace NoPonto.Data.Repositories;

public interface IHistoricoEventoRepository
{
    Task PersistirAsync(EventoViagem evento, CancellationToken ct);
    async Task<HistoricoBatchResult> PersistirLoteAsync(IReadOnlyList<EventoViagem> eventos,
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        foreach (var evento in eventos) await PersistirAsync(evento, ct);
        return new(eventos.Count, eventos.Count(e => e.Tipo == "PassagemParada"));
    }
}

public sealed record HistoricoBatchResult(int EventosInseridos, int PassagensInseridas,
    int PrevisoesEtaFechadas = 0, int PassagensDuplicadas = 0);

public sealed class EventoViagemPayloadConflictException(
    string eventId, IReadOnlyList<string> camposDivergentes, bool camposTruncados)
    : FormatException("EventId reutilizado com outro payload.")
{
    public string EventId { get; } = eventId;
    public IReadOnlyList<string> CamposDivergentes { get; } = camposDivergentes;
    public bool CamposTruncados { get; } = camposTruncados;
}

/// <summary>
/// Passagem na mesma transação do outbox; ACK só depois do commit.
/// EventosViagem não recebe escrita nova: a tabela fica para arquivamento
/// posterior e a chave única do histórico é a trava permanente da passagem.
/// </summary>
public sealed class HistoricoEventoRepository(NpgsqlDataSource source, IEtaV2Repository? etaV2 = null,
    EtaV2Metrics? etaV2Metrics = null)
    : IHistoricoEventoRepository
{
    public async Task PersistirAsync(EventoViagem e, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var result = await PersistirLoteAsync([e], connection, transaction, ct);
        await transaction.CommitAsync(ct);
        etaV2Metrics?.Realize(result.PrevisoesEtaFechadas);
    }

    public async Task<HistoricoBatchResult> PersistirLoteAsync(IReadOnlyList<EventoViagem> eventos,
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        if (eventos.Count == 0) return new(0, 0);
        foreach (var evento in eventos) EventoViagemValidator.Validar(evento);
        await using var batch = new NpgsqlBatch(connection, transaction);
        foreach (var e in eventos)
        {
            var command = new NpgsqlBatchCommand("""
                WITH estrutura AS (
                    SELECT o."Id"
                    FROM "OcorrenciasParadasPadroes" o
                    JOIN "PadroesVersoes" v ON v."Id"=o."PadraoVersaoId"
                    JOIN "PadroesOperacionais" p ON p."Id"=v."PadraoOperacionalId"
                    JOIN "Sentidos" s ON s."Id"=p."SentidoId"
                    JOIN "Linhas" l ON l."Id"=s."LinhaId"
                    WHERE @tipo='PassagemParada' AND o."Id"=@ocorrencia
                      AND v."Id"=@versao AND p."Id"=@padrao AND o."ParadaId"=@parada
                      AND o."Ordem"=@ordem_parada AND o."PosicaoTracado"=@posicao
                      AND s."Id"=@sentido AND s."LinhaId"=@linha AND l."Codigo"=@codigo
                ), historico AS (
                    INSERT INTO "HistoricoPassagens"
                        ("Id","Ativo","CreatedAt","Ordem","CodigoLinha","ParadaId",
                         "ViagemId","SentidoId","TimestampPassagem","PosicaoNaRota",
                         "DistanciaParadaMetros","TimestampGps","TimestampRegistro","VelocidadeInstantanea",
                         "VelocidadeMedia","HoraDia","DiaSemana","PadraoVersaoId",
                         "OcorrenciaParadaPadraoId","Volta")
                    SELECT gen_random_uuid(),true,now(),@ordem_veiculo,@codigo,@parada,
                        @viagem,@sentido,
                        @passagem,@posicao,NULL,@gps,now(),@velocidade,@media,@hora,@dia,
                        @versao,@ocorrencia,@volta
                    FROM estrutura
                    ON CONFLICT ("ViagemId","OcorrenciaParadaPadraoId","Volta")
                        WHERE "ViagemId" IS NOT NULL
                          AND "OcorrenciaParadaPadraoId" IS NOT NULL
                          AND "Volta" IS NOT NULL
                    DO NOTHING
                    RETURNING 1
                )
                SELECT @tipo<>'PassagemParada' OR EXISTS(SELECT 1 FROM estrutura),
                    (SELECT count(*)::int FROM historico)
                """);
            AddParameters(command, e);
            batch.BatchCommands.Add(command);
        }

        var insertedPassages = 0;
        var duplicatePassages = 0;
        var invalidStructure = false;
        await using (var reader = await batch.ExecuteReaderAsync(ct))
        {
            for (var i = 0; i < eventos.Count; i++)
            {
                if (!await reader.ReadAsync(ct)) throw new InvalidOperationException("Resultado incompleto do batch histórico.");
                var structureOk = reader.GetBoolean(0);
                var inserted = reader.GetInt32(1);
                if (!structureOk) invalidStructure = true;
                insertedPassages += inserted;
                if (structureOk && eventos[i].Tipo == "PassagemParada" && inserted == 0)
                    duplicatePassages++;
                if (i + 1 < eventos.Count && !await reader.NextResultAsync(ct))
                    throw new InvalidOperationException("Resultado incompleto do batch histórico.");
            }
        }
        if (invalidStructure) throw new FormatException("Ocorrência incompatível com a estrutura relacional.");
        var etaClosures = 0;
        if (etaV2 is not null)
            foreach (var passage in eventos.Where(x => x.Tipo == "PassagemParada"))
                etaClosures += await etaV2.ClosePassageAsync(passage, connection, transaction, ct);
        return new(0, insertedPassages, etaClosures, duplicatePassages);
    }

    private static void AddParameters(NpgsqlBatchCommand command, EventoViagem e)
    {
        command.Parameters.AddWithValue("tipo", e.Tipo);
        command.Parameters.AddWithValue("ordem_veiculo", e.OrdemVeiculo);
        command.Parameters.AddWithValue("codigo", e.CodigoLinha);
        command.Parameters.Add(new NpgsqlParameter("padrao", NpgsqlTypes.NpgsqlDbType.Uuid)
            { Value = (object?)e.PadraoOperacionalId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("versao", NpgsqlTypes.NpgsqlDbType.Uuid)
            { Value = e.PadraoVersaoId });
        command.Parameters.Add(new NpgsqlParameter("linha", NpgsqlTypes.NpgsqlDbType.Uuid)
            { Value = (object?)e.LinhaId ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("volta", NpgsqlTypes.NpgsqlDbType.Integer)
            { Value = (object?)e.Volta ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("parada", NpgsqlTypes.NpgsqlDbType.Uuid)
            { Value = (object?)e.ParadaId ?? DBNull.Value });
        command.Parameters.AddWithValue("viagem", e.ViagemId);
        command.Parameters.Add(new NpgsqlParameter("ocorrencia", NpgsqlTypes.NpgsqlDbType.Uuid)
            { Value = (object?)e.OcorrenciaParadaPadraoId ?? DBNull.Value });
        command.Parameters.AddWithValue("sentido", e.SentidoId);
        command.Parameters.Add(new NpgsqlParameter("passagem", NpgsqlTypes.NpgsqlDbType.TimestampTz)
            { Value = (object?)e.TimestampPassagem?.ToUniversalTime() ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("gps", NpgsqlTypes.NpgsqlDbType.TimestampTz)
            { Value = (object?)e.TimestampGps?.ToUniversalTime() ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("posicao", NpgsqlTypes.NpgsqlDbType.Double)
            { Value = (object?)e.PosicaoLinha ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("ordem_parada", NpgsqlTypes.NpgsqlDbType.Integer)
            { Value = (object?)e.Ordem ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("velocidade", NpgsqlTypes.NpgsqlDbType.Double)
            { Value = (object?)e.VelocidadeInstantanea ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("media", NpgsqlTypes.NpgsqlDbType.Double)
            { Value = (object?)e.VelocidadeMedia ?? DBNull.Value });
        command.Parameters.AddWithValue("hora", e.TimestampPassagem?.ToUniversalTime().Hour ?? 0);
        command.Parameters.AddWithValue("dia", (int)(e.TimestampPassagem?.ToUniversalTime().DayOfWeek ?? 0));
    }
}

public static class EventoViagemValidator
{
    public static void Validar(EventoViagem e)
    {
        if (e.MotivoFim is not null && (e.Tipo != "ViagemFinalizada"
            || e.MotivoFim is not ("PerdaContinuidadeCircular" or "MudancaOperacional")))
            throw new FormatException("Motivo de encerramento inválido.");
        if (e.ViagemId == Guid.Empty || e.SentidoId == Guid.Empty || e.PadraoVersaoId == Guid.Empty
            || string.IsNullOrWhiteSpace(e.OrdemVeiculo) || string.IsNullOrWhiteSpace(e.CodigoLinha)
            || e.TimestampEvento <= DateTimeOffset.UnixEpoch || e.TimestampEvento.Offset != TimeSpan.Zero)
            throw new FormatException("Evento incompleto.");
        if (e.SchemaVersion != 2
            || e.PadraoOperacionalId is null || e.PadraoOperacionalId == Guid.Empty
            || e.LinhaId is null || e.LinhaId == Guid.Empty || e.Volta is null or < 0)
            throw new FormatException("Evento v2 incompleto.");
        var expected = e.Tipo switch {
            "ViagemIniciada" => $"inicio:{e.ViagemId:D}",
            "ViagemFinalizada" => $"fim:{e.ViagemId:D}",
            "PassagemParada" => $"passagem:{e.ViagemId:D}:{e.OcorrenciaParadaPadraoId:D}:{e.Volta}",
            _ => throw new FormatException("Tipo desconhecido.")
        };
        if (e.EventId != expected) throw new FormatException("Identidade inválida.");
        var ocorrenciaInvalida = e.OcorrenciaParadaPadraoId is null || e.OcorrenciaParadaPadraoId == Guid.Empty;
        if (e.Tipo == "PassagemParada" && (ocorrenciaInvalida
            || e.ParadaId is null || e.ParadaId == Guid.Empty || e.Ordem is null or <= 0
            || e.PosicaoLinha is not { } p || !double.IsFinite(p) || p is < 0 or > 1
            || e.TimestampPassagem is null || e.TimestampGps is null
            || e.TimestampPassagem != e.TimestampEvento || e.TimestampPassagem > e.TimestampGps
            || e.TimestampPassagem <= DateTimeOffset.UnixEpoch || e.TimestampGps <= DateTimeOffset.UnixEpoch
            || e.VelocidadeInstantanea is not { } v || !double.IsFinite(v)
            || (e.VelocidadeMedia is { } media && !double.IsFinite(media))))
            throw new FormatException("Passagem estrutural incompleta.");
    }

    internal static EventoViagem Parse(IReadOnlyDictionary<string, string> fields)
    {
        string V(string k) => fields.TryGetValue(k, out var v) ? v : throw new FormatException($"Campo ausente: {k}.");
        Guid G(string k) => Guid.Parse(V(k));
        DateTimeOffset T(string k) => DateTimeOffset.Parse(V(k), CultureInfo.InvariantCulture).ToUniversalTime();
        var schema = int.Parse(V("schema_version"), CultureInfo.InvariantCulture);
        var e = new EventoViagem(V("event_id"), V("tipo"), G("viagem_id"), V("ordem_veiculo"), V("codigo_linha"),
            G("sentido_id"), G("padrao_versao_id"),
            T("timestamp_evento"), SchemaVersion: schema,
            PadraoOperacionalId: fields.TryGetValue("padrao_operacional_id", out var po) ? Guid.Parse(po) : null,
            OcorrenciaParadaPadraoId: fields.TryGetValue("ocorrencia_parada_padrao_id", out var op) ? Guid.Parse(op) : null,
            Volta: fields.TryGetValue("volta", out var volta) ? int.Parse(volta, CultureInfo.InvariantCulture) : null,
            LinhaId: fields.TryGetValue("linha_id", out var linha) ? Guid.Parse(linha) : null,
            MotivoFim: fields.GetValueOrDefault("motivo_fim"));
        if (e.Tipo == "PassagemParada") e = e with {
            ParadaId = G("parada_id"), Ordem = int.Parse(V("ordem"), CultureInfo.InvariantCulture),
            PosicaoLinha = double.Parse(V("posicao_linha"), CultureInfo.InvariantCulture),
            TimestampPassagem = T("timestamp_passagem"), TimestampGps = T("timestamp_gps"),
            VelocidadeInstantanea = double.Parse(V("velocidade_instantanea"), CultureInfo.InvariantCulture),
            VelocidadeMedia = fields.TryGetValue("velocidade_media", out var media) ? double.Parse(media, CultureInfo.InvariantCulture) : null };
        Validar(e);
        return e;
    }
}
