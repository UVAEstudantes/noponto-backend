using NoPonto.Application.GPS;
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
    string CodigoLinha, string Modal, string? ParadaNome);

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
            SELECT l."Codigo", m."Nome", p."Nome"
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
                reader.IsDBNull(2) ? null : reader.GetString(2))
            : null;
    }

    // Frequência observada da linha (todos os padrões somados) por
    // tipo de dia/hora: viagens por hora derivadas da mediana do
    // histograma de intervalos já coletado em sombra. Feriado não
    // tem célula própria na frequência e fica sem cruzamento.
    public async Task<IReadOnlyDictionary<(string TipoDia, int Hora), double>>
        ViagensPorHoraAsync(string codigoLinha, CancellationToken ct)
    {
        var resultado = new Dictionary<(string, int), double>();
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT "TipoDia","Hora","HistogramaIntervalos"
            FROM "FrequenciaAgregados"
            WHERE upper("CodigoLinha") = upper(@linha)
            """, connection);
        command.Parameters.AddWithValue("linha", codigoLinha);
        var histogramas = new Dictionary<(string, int), long[]>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var chave = (reader.GetString(0), reader.GetInt32(1));
            var histograma = reader.GetFieldValue<long[]>(2);
            if (!histogramas.TryGetValue(chave, out var soma))
                histogramas[chave] = soma = new long[histograma.Length];
            for (var i = 0; i < Math.Min(soma.Length, histograma.Length); i++)
                soma[i] += histograma[i];
        }
        foreach (var (chave, histograma) in histogramas)
        {
            var medianaSegundos = FrequenciaAgregado.PercentilSegundos(
                FrequenciaAgregado.NormalizarHistograma(histograma), 0.5);
            if (medianaSegundos is > 0)
                resultado[chave] = Math.Round(3600 / medianaSegundos.Value, 1);
        }
        return resultado;
    }
}
