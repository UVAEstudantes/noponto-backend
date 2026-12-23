using NoPonto.Application.GPS;
using Npgsql;
using NpgsqlTypes;

namespace NoPonto.Data.Repositories;

// Agregados de frequencia observada: uma linha por
// padrao/tipo de dia/hora, escrita aditiva em lote no flush. Tabela
// pequena por desenho; o tamanho fisico e conferido a cada flush e a
// coleta para sozinha no teto (Frequencia:OrcamentoMb).
public sealed record FrequenciaArmazenamento(
    long TamanhoBytes, long Celulas, long Padroes, long Linhas,
    long Passagens, long Intervalos,
    DateTimeOffset? PrimeiraObservacaoEmUtc,
    DateTimeOffset? UltimaAtualizacaoEmUtc);

// Linha de cobertura para o painel: um padrao com os totais somados das
// celulas dele, sem abrir tipo de dia/hora.
public sealed record FrequenciaCoberturaPadrao(
    string CodigoLinha, Guid SentidoId, Guid PadraoVersaoId,
    long Passagens, long Intervalos, long CelulasComIntervalo,
    int DiasObservadosMax,
    DateTimeOffset? PrimeiraObservacaoEmUtc,
    DateTimeOffset? UltimaAtualizacaoEmUtc);

// Amostra somada de uma faixa tipo de dia x hora, no recorte pedido ao
// painel (todas as linhas ou uma linha): alimenta o grafico de amostra e
// prontidao por hora. O histograma somado permite mediana/p25/p75 do
// recorte sem guardar intervalo individual.
public sealed record FrequenciaPorHora(
    string TipoDia, int Hora,
    long Passagens, long Intervalos, long Padroes, long Linhas,
    long Celulas, long CelulasComAmostraMinima,
    long[] HistogramaIntervalos);

// Identidade estrutural de uma versao de padrao, para a leitura publica
// responder linha/sentido mesmo antes da primeira passagem medida.
public sealed record FrequenciaPadraoIdentidade(
    Guid PadraoVersaoId, Guid PadraoOperacionalId, Guid SentidoId,
    string CodigoLinha);

public sealed class FrequenciaRepository(NpgsqlDataSource source)
{
    public async Task GravarAsync(IReadOnlyList<FrequenciaAgregado> deltas,
        CancellationToken ct)
    {
        if (deltas.Count == 0) return;
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        foreach (var delta in deltas)
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO "FrequenciaAgregados" (
                    "CodigoLinha","SentidoId","PadraoVersaoId","TipoDia","Hora",
                    "Passagens","Intervalos","SomaIntervalosSegundos",
                    "HistogramaIntervalos","DiasObservados","UltimaDataRio",
                    "PrimeiraObservacaoEmUtc","AtualizadoEmUtc")
                VALUES (@linha,@sentido,@versao,@tipoDia,@hora,
                    @passagens,@intervalos,@soma,@histograma,1,@data,now(),now())
                ON CONFLICT ("CodigoLinha","SentidoId","PadraoVersaoId","TipoDia","Hora")
                DO UPDATE SET
                    "Passagens"="FrequenciaAgregados"."Passagens"+EXCLUDED."Passagens",
                    "Intervalos"="FrequenciaAgregados"."Intervalos"+EXCLUDED."Intervalos",
                    "SomaIntervalosSegundos"="FrequenciaAgregados"."SomaIntervalosSegundos"
                        +EXCLUDED."SomaIntervalosSegundos",
                    "HistogramaIntervalos"=ARRAY(
                        SELECT "FrequenciaAgregados"."HistogramaIntervalos"[i]
                             + EXCLUDED."HistogramaIntervalos"[i]
                        FROM generate_series(1, 16) AS i),
                    "DiasObservados"="FrequenciaAgregados"."DiasObservados"
                        + CASE WHEN "FrequenciaAgregados"."UltimaDataRio" < EXCLUDED."UltimaDataRio"
                               THEN 1 ELSE 0 END,
                    "UltimaDataRio"=GREATEST("FrequenciaAgregados"."UltimaDataRio",
                        EXCLUDED."UltimaDataRio"),
                    "AtualizadoEmUtc"=now()
                """, connection, transaction);
            command.Parameters.AddWithValue("linha", delta.CodigoLinha);
            command.Parameters.AddWithValue("sentido", delta.SentidoId);
            command.Parameters.AddWithValue("versao", delta.PadraoVersaoId);
            command.Parameters.AddWithValue("tipoDia", delta.TipoDia);
            command.Parameters.AddWithValue("hora", delta.Hora);
            command.Parameters.AddWithValue("passagens", delta.Passagens);
            command.Parameters.AddWithValue("intervalos", delta.Intervalos);
            command.Parameters.AddWithValue("soma", delta.SomaIntervalosSegundos);
            command.Parameters.AddWithValue("histograma",
                FrequenciaAgregado.NormalizarHistograma(delta.HistogramaIntervalos));
            command.Parameters.AddWithValue("data",
                delta.DataRio ?? DateOnly.FromDateTime(DateTime.UtcNow));
            await command.ExecuteNonQueryAsync(ct);
        }
        // Mesma passagem, recorte diário por linha: é o que permite
        // cruzar viagens GPS só nas datas da janela Jaé. O agregado
        // por padrão acima não guarda data e misturaria períodos.
        // Retenção de 120 dias (janela móvel máxima de 84 + margem),
        // podada no próprio flush pelo índice de data.
        foreach (var diaria in deltas
            .Where(d => d.Passagens > 0)
            .GroupBy(d => (d.CodigoLinha, d.TipoDia, d.Hora,
                Data: d.DataRio ?? DateOnly.FromDateTime(DateTime.UtcNow))))
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO "FrequenciaDiariaAgregados" (
                    "CodigoLinha","TipoDia","Hora","DataRio","Passagens")
                VALUES (@linha,@tipoDia,@hora,@data,@passagens)
                ON CONFLICT ("CodigoLinha","TipoDia","Hora","DataRio")
                DO UPDATE SET "Passagens"=
                    "FrequenciaDiariaAgregados"."Passagens"
                    + EXCLUDED."Passagens"
                """, connection, transaction);
            command.Parameters.AddWithValue("linha", diaria.Key.CodigoLinha);
            command.Parameters.AddWithValue("tipoDia", diaria.Key.TipoDia);
            command.Parameters.AddWithValue("hora", diaria.Key.Hora);
            command.Parameters.AddWithValue("data", diaria.Key.Data);
            command.Parameters.AddWithValue("passagens",
                diaria.Sum(d => d.Passagens));
            await command.ExecuteNonQueryAsync(ct);
        }
        var dataMaxima = deltas.Max(d =>
            d.DataRio ?? DateOnly.FromDateTime(DateTime.UtcNow));
        await using (var poda = new NpgsqlCommand("""
            DELETE FROM "FrequenciaDiariaAgregados"
            WHERE "DataRio" < @limite
            """, connection, transaction))
        {
            poda.Parameters.AddWithValue("limite", dataMaxima.AddDays(-119));
            await poda.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    public async Task<FrequenciaPadraoIdentidade?> IdentidadeDoPadraoAsync(
        Guid padraoVersaoId, CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            SELECT v."Id", v."PadraoOperacionalId", po."SentidoId", l."Codigo"
            FROM "PadroesVersoes" v
            JOIN "PadroesOperacionais" po ON po."Id" = v."PadraoOperacionalId"
            JOIN "Sentidos" s ON s."Id" = po."SentidoId"
            JOIN "Linhas" l ON l."Id" = s."LinhaId"
            WHERE v."Id" = @versao
            """);
        command.Parameters.AddWithValue("versao", padraoVersaoId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new FrequenciaPadraoIdentidade(reader.GetGuid(0), reader.GetGuid(1),
                reader.GetGuid(2), reader.GetString(3))
            : null;
    }

    // Todas as celulas tipo de dia x hora de um padrao numa chamada: no
    // maximo 72 linhas, leitura cacheada no controller publico.
    public async Task<IReadOnlyList<FrequenciaAgregado>> ListarDoPadraoAsync(
        Guid padraoVersaoId, CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            SELECT "CodigoLinha","SentidoId","PadraoVersaoId","TipoDia","Hora",
                "Passagens","Intervalos","SomaIntervalosSegundos",
                "HistogramaIntervalos","DiasObservados",
                "PrimeiraObservacaoEmUtc","AtualizadoEmUtc"
            FROM "FrequenciaAgregados"
            WHERE "PadraoVersaoId" = @versao
            ORDER BY CASE "TipoDia" WHEN 'util' THEN 0 WHEN 'sabado' THEN 1
                WHEN 'domingo' THEN 2 ELSE 3 END, "Hora"
            """);
        command.Parameters.AddWithValue("versao", padraoVersaoId);
        var resultado = new List<FrequenciaAgregado>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            resultado.Add(new FrequenciaAgregado(
                reader.GetString(0), reader.GetGuid(1), reader.GetGuid(2),
                reader.GetString(3), reader.GetInt32(4),
                reader.GetInt64(5), reader.GetInt64(6), reader.GetDouble(7),
                FrequenciaAgregado.NormalizarHistograma(
                    reader.GetFieldValue<long[]>(8)),
                reader.GetInt32(9),
                PrimeiraObservacaoEmUtc: reader.GetFieldValue<DateTimeOffset>(10),
                AtualizadoEmUtc: reader.GetFieldValue<DateTimeOffset>(11)));
        return resultado;
    }

    public async Task<IReadOnlyList<FrequenciaCoberturaPadrao>> CoberturaAsync(
        string? codigoLinha, int limite, CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            SELECT "CodigoLinha","SentidoId","PadraoVersaoId",
                sum("Passagens")::bigint, sum("Intervalos")::bigint,
                count(*) FILTER (WHERE "Intervalos" > 0),
                max("DiasObservados"),
                min("PrimeiraObservacaoEmUtc"), max("AtualizadoEmUtc")
            FROM "FrequenciaAgregados"
            WHERE (@linha IS NULL OR upper("CodigoLinha") = upper(@linha))
            GROUP BY "CodigoLinha","SentidoId","PadraoVersaoId"
            ORDER BY sum("Passagens") DESC, "CodigoLinha", "PadraoVersaoId"
            LIMIT @limite
            """);
        command.Parameters.Add(new NpgsqlParameter("linha", NpgsqlDbType.Varchar)
        {
            Value = (object?)codigoLinha ?? DBNull.Value
        });
        command.Parameters.AddWithValue("limite", limite);
        var resultado = new List<FrequenciaCoberturaPadrao>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            resultado.Add(new FrequenciaCoberturaPadrao(
                reader.GetString(0), reader.GetGuid(1), reader.GetGuid(2),
                reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5),
                reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
                reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8)));
        return resultado;
    }

    // No maximo 72 linhas (3 tipos de dia x 24 horas). O filtro de linha e
    // o mesmo da cobertura: com linha, o grafico e daquela linha; sem, e o
    // total gravado. Celula pronta e a que ja fechou a amostra minima de
    // intervalos configurada na coleta.
    public async Task<IReadOnlyList<FrequenciaPorHora>> PorHoraAsync(
        string? codigoLinha, int minAmostraIntervalos, CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            SELECT "TipoDia", "Hora",
                sum("Passagens")::bigint, sum("Intervalos")::bigint,
                count(DISTINCT "PadraoVersaoId"),
                count(DISTINCT "CodigoLinha"),
                count(*),
                count(*) FILTER (WHERE "Intervalos" >= @minAmostra),
                ARRAY[coalesce(sum("HistogramaIntervalos"[1]), 0)::bigint, coalesce(sum("HistogramaIntervalos"[2]), 0)::bigint, coalesce(sum("HistogramaIntervalos"[3]), 0)::bigint, coalesce(sum("HistogramaIntervalos"[4]), 0)::bigint, coalesce(sum("HistogramaIntervalos"[5]), 0)::bigint, coalesce(sum("HistogramaIntervalos"[6]), 0)::bigint, coalesce(sum("HistogramaIntervalos"[7]), 0)::bigint, coalesce(sum("HistogramaIntervalos"[8]), 0)::bigint, coalesce(sum("HistogramaIntervalos"[9]), 0)::bigint, coalesce(sum("HistogramaIntervalos"[10]), 0)::bigint, coalesce(sum("HistogramaIntervalos"[11]), 0)::bigint, coalesce(sum("HistogramaIntervalos"[12]), 0)::bigint, coalesce(sum("HistogramaIntervalos"[13]), 0)::bigint, coalesce(sum("HistogramaIntervalos"[14]), 0)::bigint, coalesce(sum("HistogramaIntervalos"[15]), 0)::bigint, coalesce(sum("HistogramaIntervalos"[16]), 0)::bigint]
            FROM "FrequenciaAgregados"
            WHERE (@linha IS NULL OR upper("CodigoLinha") = upper(@linha))
            GROUP BY "TipoDia", "Hora"
            ORDER BY CASE "TipoDia" WHEN 'util' THEN 0 WHEN 'sabado' THEN 1
                WHEN 'domingo' THEN 2 ELSE 3 END, "Hora"
            """);
        command.Parameters.Add(new NpgsqlParameter("linha", NpgsqlDbType.Varchar)
        {
            Value = (object?)codigoLinha ?? DBNull.Value
        });
        command.Parameters.AddWithValue("minAmostra", minAmostraIntervalos);
        var resultado = new List<FrequenciaPorHora>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            resultado.Add(new FrequenciaPorHora(
                reader.GetString(0), reader.GetInt32(1),
                reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4),
                reader.GetInt64(5), reader.GetInt64(6), reader.GetInt64(7),
                FrequenciaAgregado.NormalizarHistograma(
                    reader.GetFieldValue<long[]>(8))));
        return resultado;
    }

    public async Task<FrequenciaArmazenamento> ArmazenamentoAsync(
        CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            SELECT pg_total_relation_size('"FrequenciaAgregados"'),
                count(*), count(DISTINCT "PadraoVersaoId"),
                count(DISTINCT "CodigoLinha"),
                coalesce(sum("Passagens"), 0)::bigint,
                coalesce(sum("Intervalos"), 0)::bigint,
                min("PrimeiraObservacaoEmUtc"), max("AtualizadoEmUtc")
            FROM "FrequenciaAgregados"
            """);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new FrequenciaArmazenamento(
            reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2),
            reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5),
            reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
            reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7));
    }

    public async Task<long> TamanhoBytesAsync(CancellationToken ct)
    {
        await using var command = source.CreateCommand(
            "SELECT pg_total_relation_size('\"FrequenciaAgregados\"')");
        var valor = await command.ExecuteScalarAsync(ct);
        return valor is long tamanho ? tamanho : 0;
    }
}
