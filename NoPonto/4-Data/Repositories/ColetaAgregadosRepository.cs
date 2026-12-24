using System.Text.Json;
using NoPonto.Application.GPS;
using Npgsql;
using NpgsqlTypes;

namespace NoPonto.Data.Repositories;

// Agregados da coleta de continuidade/ITS shadow: uma linha por hora e
// fonte, contadores e medidores em jsonb de bigint. Fora do EF, como a
// frequencia: escrita em lote no flush de 1 minuto (no maximo 2 linhas
// por flush) e poda da retencao na mesma transacao. Tabela pequena por
// desenho; nenhuma linha por evento.
public sealed record ColetaFonteResumo(
    string Fonte, int HorasComColeta,
    DateTimeOffset? PrimeiraHoraUtc, DateTimeOffset? UltimaHoraUtc,
    IReadOnlyDictionary<string, long> Contadores,
    IReadOnlyDictionary<string, long> MedidoresMaximos);

public sealed record ColetaArmazenamento(
    long TamanhoBytes, long Linhas,
    DateTimeOffset? PrimeiraHoraUtc, DateTimeOffset? UltimaHoraUtc);

public sealed class ColetaAgregadosRepository(NpgsqlDataSource source)
{
    public async Task GravarAsync(IReadOnlyList<ColetaAgregadoDelta> deltas,
        DateTimeOffset limiteRetencaoUtc, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        foreach (var delta in deltas)
        {
            // Insere o balde da hora ja com o delta; se ele ja existe,
            // mescla em C# sobre a linha travada. Um unico worker grava,
            // entao nao ha corrida de verdade, mas o FOR UPDATE mantem a
            // mescla correta mesmo com outra instancia no ar.
            await using var insercao = new NpgsqlCommand("""
                INSERT INTO "ColetaContinuidadeAgregados" (
                    "HoraUtc","Fonte","Contadores","Medidores","AtualizadoEmUtc")
                VALUES (@hora,@fonte,@contadores,@medidores,now())
                ON CONFLICT ("HoraUtc","Fonte") DO NOTHING
                RETURNING 1
                """, connection, transaction);
            insercao.Parameters.AddWithValue("hora", delta.HoraUtc);
            insercao.Parameters.AddWithValue("fonte", delta.Fonte);
            insercao.Parameters.Add(new NpgsqlParameter("contadores", NpgsqlDbType.Jsonb)
            {
                Value = JsonSerializer.Serialize(delta.Contadores)
            });
            insercao.Parameters.Add(new NpgsqlParameter("medidores", NpgsqlDbType.Jsonb)
            {
                Value = JsonSerializer.Serialize(delta.Medidores)
            });
            if (await insercao.ExecuteScalarAsync(ct) is not null) continue;

            Dictionary<string, long> contadores, medidores;
            await using (var leitura = new NpgsqlCommand("""
                SELECT "Contadores","Medidores"
                FROM "ColetaContinuidadeAgregados"
                WHERE "HoraUtc" = @hora AND "Fonte" = @fonte
                FOR UPDATE
                """, connection, transaction))
            {
                leitura.Parameters.AddWithValue("hora", delta.HoraUtc);
                leitura.Parameters.AddWithValue("fonte", delta.Fonte);
                await using var reader = await leitura.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct)) continue;
                contadores = LerMapa(reader.GetString(0));
                medidores = LerMapa(reader.GetString(1));
            }
            await using var atualizacao = new NpgsqlCommand("""
                UPDATE "ColetaContinuidadeAgregados"
                SET "Contadores" = @contadores, "Medidores" = @medidores,
                    "AtualizadoEmUtc" = now()
                WHERE "HoraUtc" = @hora AND "Fonte" = @fonte
                """, connection, transaction);
            atualizacao.Parameters.AddWithValue("hora", delta.HoraUtc);
            atualizacao.Parameters.AddWithValue("fonte", delta.Fonte);
            atualizacao.Parameters.Add(new NpgsqlParameter("contadores", NpgsqlDbType.Jsonb)
            {
                Value = JsonSerializer.Serialize(
                    ColetaAgregadosService.MesclarContadores(contadores, delta.Contadores))
            });
            atualizacao.Parameters.Add(new NpgsqlParameter("medidores", NpgsqlDbType.Jsonb)
            {
                Value = JsonSerializer.Serialize(
                    ColetaAgregadosService.MesclarMedidores(medidores, delta.Medidores))
            });
            await atualizacao.ExecuteNonQueryAsync(ct);
        }
        // Retencao enxuta podada no proprio flush, pelo prefixo da PK.
        await using (var poda = new NpgsqlCommand("""
            DELETE FROM "ColetaContinuidadeAgregados"
            WHERE "HoraUtc" < @limite
            """, connection, transaction))
        {
            poda.Parameters.AddWithValue("limite", limiteRetencaoUtc);
            await poda.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    // Resumo do periodo: no maximo 2 linhas por hora do recorte (7 dias =
    // 336 linhas), mescladas em memoria. So leitura de painel.
    public async Task<IReadOnlyList<ColetaFonteResumo>> ResumoAsync(
        DateTimeOffset desdeUtc, CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            SELECT "Fonte","HoraUtc","Contadores","Medidores"
            FROM "ColetaContinuidadeAgregados"
            WHERE "HoraUtc" >= @desde
            ORDER BY "Fonte","HoraUtc"
            """);
        command.Parameters.AddWithValue("desde", desdeUtc);
        var porFonte = new Dictionary<string, (
            int Horas, DateTimeOffset Primeira, DateTimeOffset Ultima,
            Dictionary<string, long> Contadores,
            Dictionary<string, long> Medidores)>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var fonte = reader.GetString(0);
            var hora = reader.GetFieldValue<DateTimeOffset>(1);
            var contadores = LerMapa(reader.GetString(2));
            var medidores = LerMapa(reader.GetString(3));
            if (!porFonte.TryGetValue(fonte, out var atual))
                porFonte[fonte] = (1, hora, hora, contadores, medidores);
            else
                porFonte[fonte] = (
                    atual.Horas + 1, atual.Primeira, hora,
                    ColetaAgregadosService.MesclarContadores(
                        atual.Contadores, contadores),
                    ColetaAgregadosService.MesclarMedidores(
                        atual.Medidores, medidores));
        }
        return porFonte
            .OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => new ColetaFonteResumo(
                x.Key, x.Value.Horas, x.Value.Primeira, x.Value.Ultima,
                x.Value.Contadores, x.Value.Medidores))
            .ToArray();
    }

    public async Task<ColetaArmazenamento> ArmazenamentoAsync(CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            SELECT pg_total_relation_size('"ColetaContinuidadeAgregados"'),
                count(*), min("HoraUtc"), max("HoraUtc")
            FROM "ColetaContinuidadeAgregados"
            """);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new ColetaArmazenamento(
            reader.GetInt64(0), reader.GetInt64(1),
            reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2),
            reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3));
    }

    private static Dictionary<string, long> LerMapa(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, long>>(json)
        ?? new Dictionary<string, long>(StringComparer.Ordinal);
}
