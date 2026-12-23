using NoPonto.Application.Jae;
using Npgsql;
using NpgsqlTypes;

namespace NoPonto.Data.Repositories;

// Agregado Jaé importado: uma linha por serviço/sentido/tipo de
// dia/hora da janela vigente. Importação substitui o perfil inteiro
// numa transação (validada antes), então leitura nunca mistura duas
// janelas. Tabela pequena por desenho (~100 mil células, dezenas de
// MB no pior caso) e sem dado individual.
public sealed record JaeJanela(
    DateOnly JanelaInicio, DateOnly JanelaFim, DateTimeOffset ImportadoEmUtc);

public sealed record JaeServicoResumo(
    string Servico, string Modo, string Descricao, long Passageiros);

// Identidade da versão do padrão para a leitura por padrão (mesma
// chave da frequência e da tela da linha): código e modal da linha
// e, quando a parada pedida ocorre nesse padrão, o nome dela para
// casar a estação BRT no Jaé.
public sealed record JaePadraoIdentidade(
    string CodigoLinha, string Modal, string? ParadaNome,
    string NomeLinha = "");

// Cobertura do perfil para o painel: células de linha (estação BRT
// fora, ela é catraca e não tem índice) por modal/tipo de dia, com
// quantas têm viagens GPS nas datas da janela e quantas fecham as
// réguas do índice. As réguas vêm de JaePerfil, as mesmas da
// leitura pública, para o painel não contar outra história.
public sealed record JaeCoberturaCelulas(
    string Modo, string TipoDia, long Celulas, long CelulasComViagens,
    long CelulasComIndice, long CelulasSemViagens);

public sealed record JaeCoberturaGps(
    DateOnly? PrimeiraData, DateOnly? UltimaData,
    long DatasNaJanela, long CelulasDiariasNaJanela);

public sealed class JaeRepository(NpgsqlDataSource source)
{
    public async Task<JaeImportacaoResultado> ImportarAsync(
        JaeImportacao importacao, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var limpar = new NpgsqlCommand(
            """DELETE FROM "JaePerfilAgregados" """, connection, transaction))
            await limpar.ExecuteNonQueryAsync(ct);

        // O writer do COPY precisa fechar antes do commit: com ele
        // aberto a conexão segue em modo de importação e o commit
        // falha, derrubando a importação inteira.
        await using (var writer = await connection.BeginBinaryImportAsync(
            """COPY "JaePerfilAgregados" ("Servico","Modo","Descricao","Sentido","TipoDia","Hora","Passageiros","Dias","JanelaInicio","JanelaFim","ImportadoEmUtc") FROM STDIN (FORMAT BINARY)""",
            ct))
        {
            var agora = DateTimeOffset.UtcNow;
            foreach (var celula in importacao.Perfil)
            {
                await writer.StartRowAsync(ct);
                await writer.WriteAsync(celula.Servico, NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(celula.Modo, NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(celula.Descricao ?? "", NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(celula.Sentido ?? "", NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(celula.TipoDia, NpgsqlDbType.Varchar, ct);
                await writer.WriteAsync(celula.Hora, NpgsqlDbType.Integer, ct);
                await writer.WriteAsync(celula.Passageiros, NpgsqlDbType.Bigint, ct);
                await writer.WriteAsync(celula.Dias, NpgsqlDbType.Integer, ct);
                await writer.WriteAsync(importacao.JanelaInicio, NpgsqlDbType.Date, ct);
                await writer.WriteAsync(importacao.JanelaFim, NpgsqlDbType.Date, ct);
                await writer.WriteAsync(agora, NpgsqlDbType.TimestampTz, ct);
            }
            await writer.CompleteAsync(ct);
        }
        await transaction.CommitAsync(ct);

        var servicos = importacao.Perfil
            .Select(c => (c.Modo, c.Servico)).Distinct().ToArray();
        return new JaeImportacaoResultado(
            importacao.JanelaInicio, importacao.JanelaFim,
            importacao.Perfil.Count, servicos.Length,
            servicos.Count(s => JaePerfil.EhEstacaoBrt(s.Modo, s.Servico)),
            importacao.Perfil.Sum(c => c.Passageiros));
    }

    public async Task<JaeJanela?> JanelaAsync(CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT "JanelaInicio","JanelaFim",max("ImportadoEmUtc")
            FROM "JaePerfilAgregados"
            GROUP BY "JanelaInicio","JanelaFim"
            ORDER BY "JanelaFim" DESC LIMIT 1
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new JaeJanela(reader.GetFieldValue<DateOnly>(0),
            reader.GetFieldValue<DateOnly>(1),
            reader.GetFieldValue<DateTimeOffset>(2));
    }

    // Células de um serviço (todos os sentidos somados por tipo de
    // dia/hora quando sentido não é pedido). Código casa sem caixa:
    // linha do app é "SP864", estação BRT é "TBTIG".
    public async Task<IReadOnlyList<JaeCelula>> PerfilDoServicoAsync(
        string servico, string? modo, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT "Servico","Modo",max("Descricao"),"Sentido","TipoDia",
                   "Hora",sum("Passageiros"),max("Dias")
            FROM "JaePerfilAgregados"
            WHERE (upper("Servico") = upper(@servico)
                   OR (@servico ~ '^[0-9]+$' AND "Servico" ~ '^[0-9]+$'
                       AND ltrim("Servico", '0')
                           = ltrim(@servico, '0')))
              AND (@modo::varchar IS NULL OR upper("Modo") = upper(@modo))
            GROUP BY "Servico","Modo","Sentido","TipoDia","Hora"
            ORDER BY "TipoDia","Hora"
            """, connection);
        command.Parameters.AddWithValue("servico", servico);
        command.Parameters.AddWithValue("modo",
            (object?)modo ?? DBNull.Value);
        var celulas = new List<JaeCelula>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            celulas.Add(new JaeCelula(
                reader.GetString(0), reader.GetString(1),
                reader.GetString(2), reader.GetString(3),
                reader.GetString(4), reader.GetInt32(5),
                reader.GetInt64(6), reader.GetInt32(7)));
        return celulas;
    }

    public async Task<IReadOnlyList<JaeServicoResumo>> EstacoesBrtAsync(
        CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT "Servico",max("Descricao"),sum("Passageiros")
            FROM "JaePerfilAgregados"
            WHERE upper("Modo") = 'BRT'
              AND upper("Servico") ~ '^(T[A-Z]|PCP)'
            GROUP BY "Servico" ORDER BY 3 DESC
            """, connection);
        var estacoes = new List<JaeServicoResumo>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            estacoes.Add(new JaeServicoResumo(
                reader.GetString(0), "BRT", reader.GetString(1),
                reader.GetInt64(2)));
        return estacoes;
    }

    public async Task<JaePadraoIdentidade?> IdentidadeDoPadraoAsync(
        Guid padraoVersaoId, Guid? paradaId, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT l."Codigo", m."Nome", p."Nome", l."Nome"
            FROM "PadroesVersoes" v
            JOIN "PadroesOperacionais" po
              ON po."Id" = v."PadraoOperacionalId"
            JOIN "Sentidos" s ON s."Id" = po."SentidoId"
            JOIN "Linhas" l ON l."Id" = s."LinhaId"
            JOIN "Modais" m ON m."Id" = l."ModalId"
            LEFT JOIN "OcorrenciasParadasPadroes" o
              ON o."PadraoVersaoId" = v."Id"
             AND o."ParadaId" = @parada
            LEFT JOIN "Paradas" p ON p."Id" = o."ParadaId"
            WHERE v."Id" = @versao
            LIMIT 1
            """, connection);
        command.Parameters.AddWithValue("versao", padraoVersaoId);
        command.Parameters.AddWithValue("parada",
            (object?)paradaId ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new JaePadraoIdentidade(reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3))
            : null;
    }

    // Viagens GPS da linha por tipo de dia/hora somadas só das
    // datas dentro da janela Jaé, da tabela diária da frequência.
    // É a interseção de datas do índice: embarque de uma janela
    // dividido por viagem de outro período não forma índice, então
    // viagem fora da janela simplesmente não entra, e célula sem
    // viagem nessas datas fica sem índice. Feriado não vem: a
    // coleta GPS classifica util/sabado/domingo.
    public async Task<IReadOnlyDictionary<(string TipoDia, int Hora),
        JaeViagensCelula>> ViagensNasDatasAsync(string codigoLinha,
        JaeJanela janela, CancellationToken ct)
    {
        var resultado = new Dictionary<(string, int), JaeViagensCelula>();
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT "TipoDia","Hora",sum("Passagens")::bigint,
                   count(DISTINCT "DataRio")::int
            FROM "FrequenciaDiariaAgregados"
            WHERE upper("CodigoLinha") = upper(@linha)
              AND "DataRio" BETWEEN @inicio AND @fim
            GROUP BY "TipoDia","Hora"
            """, connection);
        command.Parameters.AddWithValue("linha", codigoLinha);
        command.Parameters.AddWithValue("inicio", janela.JanelaInicio);
        command.Parameters.AddWithValue("fim", janela.JanelaFim);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var celula = new JaeViagensCelula(reader.GetString(0),
                reader.GetInt32(1), reader.GetInt64(2), reader.GetInt32(3));
            resultado[(celula.TipoDia, celula.Hora)] = celula;
        }
        return resultado;
    }

    // Cobertura para o painel admin: por modal/tipo de dia, células
    // de linha do perfil, quantas têm viagem GPS nas datas da
    // janela, quantas fecham amostra + cobertura + limiar do modal
    // (índice exibível) e quantas estão sem viagem nenhuma nessas
    // datas. Estação BRT fora: catraca não tem índice de linha.
    public async Task<IReadOnlyList<JaeCoberturaCelulas>>
        CoberturaCelulasAsync(JaeJanela janela, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            WITH perfil AS (
                SELECT "Servico","Modo","TipoDia","Hora",max("Dias") AS dias
                FROM "JaePerfilAgregados"
                WHERE NOT (upper("Modo") = 'BRT'
                           AND upper("Servico") ~ '^(T[A-Z]|PCP)')
                GROUP BY "Servico","Modo","TipoDia","Hora"
            ), viagens AS (
                SELECT upper("CodigoLinha") AS linha,"TipoDia","Hora",
                       sum("Passagens") AS total,
                       count(DISTINCT "DataRio") AS dias
                FROM "FrequenciaDiariaAgregados"
                WHERE "DataRio" BETWEEN @inicio AND @fim
                GROUP BY upper("CodigoLinha"),"TipoDia","Hora"
            )
            SELECT p."Modo",p."TipoDia",count(*)::bigint,
                count(v.linha)::bigint,
                count(*) FILTER (WHERE v.total >= @minViagens
                    AND v.dias >= CASE p."TipoDia"
                        WHEN 'util' THEN @minDiasUtil
                        WHEN 'sabado' THEN @minDiasFimSemana
                        WHEN 'domingo' THEN @minDiasFimSemana
                        ELSE @minDiasFeriado END
                    AND p."TipoDia" <> 'feriado'
                    AND v.dias::double precision
                        / GREATEST(p.dias, 1) >= @coberturaMinima
                    AND lower(p."Modo") IN
                        ('ônibus','onibus','brt','vlt','van','metrô','metro')
                )::bigint,
                count(*) FILTER (WHERE v.linha IS NULL)::bigint
            FROM perfil p
            LEFT JOIN viagens v
              ON v.linha = upper(p."Servico")
             AND v."TipoDia" = p."TipoDia" AND v."Hora" = p."Hora"
            GROUP BY p."Modo",p."TipoDia"
            ORDER BY p."Modo",
                CASE p."TipoDia" WHEN 'util' THEN 0 WHEN 'sabado' THEN 1
                    WHEN 'domingo' THEN 2 ELSE 3 END
            """, connection);
        command.Parameters.AddWithValue("inicio", janela.JanelaInicio);
        command.Parameters.AddWithValue("fim", janela.JanelaFim);
        command.Parameters.AddWithValue("minViagens", JaePerfil.MinViagensTotal);
        command.Parameters.AddWithValue("minDiasUtil", JaePerfil.MinDiasGps("util"));
        command.Parameters.AddWithValue("minDiasFimSemana", JaePerfil.MinDiasGps("sabado"));
        command.Parameters.AddWithValue("minDiasFeriado", JaePerfil.MinDiasGps("feriado"));
        command.Parameters.AddWithValue("coberturaMinima", JaePerfil.CoberturaMinimaGps);
        var resultado = new List<JaeCoberturaCelulas>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            resultado.Add(new JaeCoberturaCelulas(
                reader.GetString(0), reader.GetString(1),
                reader.GetInt64(2), reader.GetInt64(3),
                reader.GetInt64(4), reader.GetInt64(5)));
        return resultado;
    }

    // Alcance da tabela diária GPS e quanto dela cai dentro da
    // janela Jaé: é o que diz se a interseção de datas existe.
    public async Task<JaeCoberturaGps> CoberturaGpsAsync(
        JaeJanela? janela, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT min("DataRio"),max("DataRio"),
                count(DISTINCT "DataRio") FILTER (
                    WHERE @inicio::date IS NOT NULL
                      AND "DataRio" BETWEEN @inicio AND @fim)::bigint,
                count(*) FILTER (
                    WHERE @inicio::date IS NOT NULL
                      AND "DataRio" BETWEEN @inicio AND @fim)::bigint
            FROM "FrequenciaDiariaAgregados"
            """, connection);
        // Parâmetro tipado: null sem tipo o Postgres não infere e a
        // consulta quebra só em runtime, sem importação vigente.
        command.Parameters.Add(new NpgsqlParameter("inicio", NpgsqlDbType.Date)
        {
            Value = (object?)janela?.JanelaInicio ?? DBNull.Value
        });
        command.Parameters.Add(new NpgsqlParameter("fim", NpgsqlDbType.Date)
        {
            Value = (object?)janela?.JanelaFim ?? DBNull.Value
        });
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new JaeCoberturaGps(
            reader.IsDBNull(0) ? null : reader.GetFieldValue<DateOnly>(0),
            reader.IsDBNull(1) ? null : reader.GetFieldValue<DateOnly>(1),
            reader.GetInt64(2), reader.GetInt64(3));
    }
}
