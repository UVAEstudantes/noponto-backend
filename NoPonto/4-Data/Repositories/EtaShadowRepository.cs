using System.Data;
using NoPonto.Application.GPS;
using Npgsql;
using NpgsqlTypes;

namespace NoPonto.Data.Repositories;

// Agregados do shadow do ETA: uma linha por celula, escrita aditiva em lote.
// Tabela pequena por desenho; o tamanho fisico e conferido a cada flush.
public sealed record EtaShadowArmazenamento(
    long TamanhoBytes, long TotalCelulas, DateTimeOffset? UltimaAtualizacaoEm);

// Foto da tabela de trechos para a leitura admin: registros agregados,
// trechos distintos, observacoes somadas e tamanho fisico das tabelas
// novas, que entra no mesmo teto de disco do shadow.
public sealed record TrechosArmazenamento(
    long Registros, long TrechosDistintos, long Observacoes,
    long LinhasComTrecho, long TamanhoBytes, DateTimeOffset? UltimaAtualizacaoEm);

// Celula da tabela de trechos para a leitura do mapa no painel admin, ja
// com a estrutura das ocorrencias de origem e destino quando ela ainda
// existe na versao gravada. Ocorrencia removida da estrutura nao apaga a
// observacao: ordem, parada e distancia vem nulas e a tela decide.
public sealed record TrechoAgregadoLeitura(
    Guid OcorrenciaOrigemId, Guid OcorrenciaDestinoId,
    Guid? ParadaOrigemId, Guid? ParadaDestinoId,
    int? OrdemOrigem, int? OrdemDestino,
    double? DistanciaAcumuladaOrigemMetros, double? DistanciaAcumuladaDestinoMetros,
    double? PosicaoTracadoOrigem, double? PosicaoTracadoDestino,
    double? ComprimentoPadraoMetros,
    string TipoDia, string Faixa,
    long Contagem, double SomaSegundos, double SomaQuadradosSegundos)
{
    // Semaforos da malha OSM no trecho, quando o lote de semaforos ja
    // foi importado para a versao. Nulo e "sem contagem", nao zero.
    public int? Semaforos { get; init; }
}

public sealed class EtaShadowRepository(NpgsqlDataSource source)
{
    public async Task GravarAsync(IReadOnlyList<EtaShadowCelula> celulas, CancellationToken ct)
    {
        if (celulas.Count == 0) return;
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        foreach (var celula in celulas)
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO "EtaShadowAgregados" (
                    "Metodo","CodigoLinha","Horizonte","TipoDia","Faixa","Capturadas",
                    "SemPrevisao","Fechadas","SemDesfecho","SomaErroSegundos",
                    "SomaErroAbsolutoSegundos","SomaQuadradosErro","Acerto1Min","Acerto2Min",
                    "Acerto5Min","DentroIntervaloIncerteza","SaltosAcima3Min","SaltosAcima5Min",
                    "ComparacoesSalto","AtualizacoesSemSentido","PerdasIdentidade",
                    "SegundosInvisivel","ExpiradasIdentidade","ExpiradasSentido",
                    "ExpiradasTerminal","ExpiradasFimServico","ExpiradasDesconhecida",
                    "HistogramaPerdaIdentidade","AtualizadoEmUtc")
                VALUES (@metodo,@linha,@horizonte,@tipoDia,@faixa,@capturadas,@semPrevisao,
                    @fechadas,@semDesfecho,@somaErro,@somaAbs,@somaQuadrados,@acerto1,@acerto2,
                    @acerto5,@dentroIntervalo,@saltos3,@saltos5,@comparacoes,@semSentido,
                    @perdas,@invisivel,@expIdentidade,@expSentido,@expTerminal,
                    @expFimServico,@expDesconhecida,@histogramaPerda,now())
                ON CONFLICT ("Metodo","CodigoLinha","Horizonte","TipoDia","Faixa") DO UPDATE SET
                    "Capturadas"="EtaShadowAgregados"."Capturadas"+EXCLUDED."Capturadas",
                    "SemPrevisao"="EtaShadowAgregados"."SemPrevisao"+EXCLUDED."SemPrevisao",
                    "Fechadas"="EtaShadowAgregados"."Fechadas"+EXCLUDED."Fechadas",
                    "SemDesfecho"="EtaShadowAgregados"."SemDesfecho"+EXCLUDED."SemDesfecho",
                    "SomaErroSegundos"="EtaShadowAgregados"."SomaErroSegundos"+EXCLUDED."SomaErroSegundos",
                    "SomaErroAbsolutoSegundos"="EtaShadowAgregados"."SomaErroAbsolutoSegundos"+EXCLUDED."SomaErroAbsolutoSegundos",
                    "SomaQuadradosErro"="EtaShadowAgregados"."SomaQuadradosErro"+EXCLUDED."SomaQuadradosErro",
                    "Acerto1Min"="EtaShadowAgregados"."Acerto1Min"+EXCLUDED."Acerto1Min",
                    "Acerto2Min"="EtaShadowAgregados"."Acerto2Min"+EXCLUDED."Acerto2Min",
                    "Acerto5Min"="EtaShadowAgregados"."Acerto5Min"+EXCLUDED."Acerto5Min",
                    "DentroIntervaloIncerteza"="EtaShadowAgregados"."DentroIntervaloIncerteza"+EXCLUDED."DentroIntervaloIncerteza",
                    "SaltosAcima3Min"="EtaShadowAgregados"."SaltosAcima3Min"+EXCLUDED."SaltosAcima3Min",
                    "SaltosAcima5Min"="EtaShadowAgregados"."SaltosAcima5Min"+EXCLUDED."SaltosAcima5Min",
                    "ComparacoesSalto"="EtaShadowAgregados"."ComparacoesSalto"+EXCLUDED."ComparacoesSalto",
                    "AtualizacoesSemSentido"="EtaShadowAgregados"."AtualizacoesSemSentido"+EXCLUDED."AtualizacoesSemSentido",
                    "PerdasIdentidade"="EtaShadowAgregados"."PerdasIdentidade"+EXCLUDED."PerdasIdentidade",
                    "SegundosInvisivel"="EtaShadowAgregados"."SegundosInvisivel"+EXCLUDED."SegundosInvisivel",
                    "ExpiradasIdentidade"="EtaShadowAgregados"."ExpiradasIdentidade"+EXCLUDED."ExpiradasIdentidade",
                    "ExpiradasSentido"="EtaShadowAgregados"."ExpiradasSentido"+EXCLUDED."ExpiradasSentido",
                    "ExpiradasTerminal"="EtaShadowAgregados"."ExpiradasTerminal"+EXCLUDED."ExpiradasTerminal",
                    "ExpiradasFimServico"="EtaShadowAgregados"."ExpiradasFimServico"+EXCLUDED."ExpiradasFimServico",
                    "ExpiradasDesconhecida"="EtaShadowAgregados"."ExpiradasDesconhecida"+EXCLUDED."ExpiradasDesconhecida",
                    "HistogramaPerdaIdentidade"=ARRAY(
                        SELECT "EtaShadowAgregados"."HistogramaPerdaIdentidade"[i]
                             + EXCLUDED."HistogramaPerdaIdentidade"[i]
                        FROM generate_series(1, 10) AS i),
                    "AtualizadoEmUtc"=now()
                """, connection, transaction);
            command.Parameters.AddWithValue("metodo", celula.Metodo);
            command.Parameters.AddWithValue("linha", celula.CodigoLinha);
            command.Parameters.AddWithValue("horizonte", celula.Horizonte);
            command.Parameters.AddWithValue("tipoDia", celula.TipoDia);
            command.Parameters.AddWithValue("faixa", celula.Faixa);
            command.Parameters.AddWithValue("capturadas", celula.Capturadas);
            command.Parameters.AddWithValue("semPrevisao", celula.SemPrevisao);
            command.Parameters.AddWithValue("fechadas", celula.Fechadas);
            command.Parameters.AddWithValue("semDesfecho", celula.SemDesfecho);
            command.Parameters.AddWithValue("somaErro", celula.SomaErroSegundos);
            command.Parameters.AddWithValue("somaAbs", celula.SomaErroAbsolutoSegundos);
            command.Parameters.AddWithValue("somaQuadrados", celula.SomaQuadradosErro);
            command.Parameters.AddWithValue("acerto1", celula.Acerto1Min);
            command.Parameters.AddWithValue("acerto2", celula.Acerto2Min);
            command.Parameters.AddWithValue("acerto5", celula.Acerto5Min);
            command.Parameters.AddWithValue("dentroIntervalo", celula.DentroIntervaloIncerteza);
            command.Parameters.AddWithValue("saltos3", celula.SaltosAcima3Min);
            command.Parameters.AddWithValue("saltos5", celula.SaltosAcima5Min);
            command.Parameters.AddWithValue("comparacoes", celula.ComparacoesSalto);
            command.Parameters.AddWithValue("semSentido", celula.AtualizacoesSemSentido);
            command.Parameters.AddWithValue("perdas", celula.PerdasIdentidade);
            command.Parameters.AddWithValue("invisivel", celula.SegundosInvisivel);
            command.Parameters.AddWithValue("expIdentidade", celula.ExpiradasIdentidade);
            command.Parameters.AddWithValue("expSentido", celula.ExpiradasSentido);
            command.Parameters.AddWithValue("expTerminal", celula.ExpiradasTerminal);
            command.Parameters.AddWithValue("expFimServico", celula.ExpiradasFimServico);
            command.Parameters.AddWithValue("expDesconhecida", celula.ExpiradasDesconhecida);
            command.Parameters.AddWithValue("histogramaPerda",
                EtaShadowRegua.Normalizar(celula.HistogramaPerdaIdentidade));
            await command.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    // Grava os deltas da serie por hora, aditivo como os agregados. O
    // histograma soma bin a bin no SQL.
    public async Task GravarSerieAsync(IReadOnlyList<EtaShadowSeriePonto> pontos, CancellationToken ct)
    {
        if (pontos.Count == 0) return;
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        foreach (var ponto in pontos)
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO "EtaShadowSerieHora" (
                    "HoraInicioUtc","CodigoLinha","Horizonte","Capturadas","SemPrevisao",
                    "Fechadas","SemDesfecho","SomaErroSegundos","SomaErroAbsolutoSegundos",
                    "Acerto2Min","Acerto5Min","SaltosAcima5Min","ComparacoesSalto",
                    "AtualizacoesSemSentido","PerdasIdentidade","SegundosInvisivel",
                    "HistogramaErroAbsoluto","ExpiradasIdentidade","ExpiradasSentido",
                    "ExpiradasTerminal","ExpiradasFimServico","ExpiradasDesconhecida",
                    "HistogramaPerdaIdentidade","AtualizadoEmUtc")
                VALUES (@hora,@linha,@horizonte,@capturadas,@semPrevisao,@fechadas,
                    @semDesfecho,@somaErro,@somaAbs,@acerto2,@acerto5,@saltos5,
                    @comparacoes,@semSentido,@perdas,@invisivel,@histograma,
                    @expIdentidade,@expSentido,@expTerminal,@expFimServico,
                    @expDesconhecida,@histogramaPerda,now())
                ON CONFLICT ("HoraInicioUtc","CodigoLinha","Horizonte") DO UPDATE SET
                    "Capturadas"="EtaShadowSerieHora"."Capturadas"+EXCLUDED."Capturadas",
                    "SemPrevisao"="EtaShadowSerieHora"."SemPrevisao"+EXCLUDED."SemPrevisao",
                    "Fechadas"="EtaShadowSerieHora"."Fechadas"+EXCLUDED."Fechadas",
                    "SemDesfecho"="EtaShadowSerieHora"."SemDesfecho"+EXCLUDED."SemDesfecho",
                    "SomaErroSegundos"="EtaShadowSerieHora"."SomaErroSegundos"+EXCLUDED."SomaErroSegundos",
                    "SomaErroAbsolutoSegundos"="EtaShadowSerieHora"."SomaErroAbsolutoSegundos"+EXCLUDED."SomaErroAbsolutoSegundos",
                    "Acerto2Min"="EtaShadowSerieHora"."Acerto2Min"+EXCLUDED."Acerto2Min",
                    "Acerto5Min"="EtaShadowSerieHora"."Acerto5Min"+EXCLUDED."Acerto5Min",
                    "SaltosAcima5Min"="EtaShadowSerieHora"."SaltosAcima5Min"+EXCLUDED."SaltosAcima5Min",
                    "ComparacoesSalto"="EtaShadowSerieHora"."ComparacoesSalto"+EXCLUDED."ComparacoesSalto",
                    "AtualizacoesSemSentido"="EtaShadowSerieHora"."AtualizacoesSemSentido"+EXCLUDED."AtualizacoesSemSentido",
                    "PerdasIdentidade"="EtaShadowSerieHora"."PerdasIdentidade"+EXCLUDED."PerdasIdentidade",
                    "SegundosInvisivel"="EtaShadowSerieHora"."SegundosInvisivel"+EXCLUDED."SegundosInvisivel",
                    "HistogramaErroAbsoluto"=ARRAY(
                        SELECT "EtaShadowSerieHora"."HistogramaErroAbsoluto"[i]
                             + EXCLUDED."HistogramaErroAbsoluto"[i]
                        FROM generate_series(1, 12) AS i),
                    "ExpiradasIdentidade"="EtaShadowSerieHora"."ExpiradasIdentidade"+EXCLUDED."ExpiradasIdentidade",
                    "ExpiradasSentido"="EtaShadowSerieHora"."ExpiradasSentido"+EXCLUDED."ExpiradasSentido",
                    "ExpiradasTerminal"="EtaShadowSerieHora"."ExpiradasTerminal"+EXCLUDED."ExpiradasTerminal",
                    "ExpiradasFimServico"="EtaShadowSerieHora"."ExpiradasFimServico"+EXCLUDED."ExpiradasFimServico",
                    "ExpiradasDesconhecida"="EtaShadowSerieHora"."ExpiradasDesconhecida"+EXCLUDED."ExpiradasDesconhecida",
                    "HistogramaPerdaIdentidade"=ARRAY(
                        SELECT "EtaShadowSerieHora"."HistogramaPerdaIdentidade"[i]
                             + EXCLUDED."HistogramaPerdaIdentidade"[i]
                        FROM generate_series(1, 10) AS i),
                    "AtualizadoEmUtc"=now()
                """, connection, transaction);
            command.Parameters.AddWithValue("hora", ponto.HoraInicioUtc);
            command.Parameters.AddWithValue("linha", ponto.CodigoLinha);
            command.Parameters.AddWithValue("horizonte", ponto.Horizonte);
            command.Parameters.AddWithValue("capturadas", ponto.Capturadas);
            command.Parameters.AddWithValue("semPrevisao", ponto.SemPrevisao);
            command.Parameters.AddWithValue("fechadas", ponto.Fechadas);
            command.Parameters.AddWithValue("semDesfecho", ponto.SemDesfecho);
            command.Parameters.AddWithValue("somaErro", ponto.SomaErroSegundos);
            command.Parameters.AddWithValue("somaAbs", ponto.SomaErroAbsolutoSegundos);
            command.Parameters.AddWithValue("acerto2", ponto.Acerto2Min);
            command.Parameters.AddWithValue("acerto5", ponto.Acerto5Min);
            command.Parameters.AddWithValue("saltos5", ponto.SaltosAcima5Min);
            command.Parameters.AddWithValue("comparacoes", ponto.ComparacoesSalto);
            command.Parameters.AddWithValue("semSentido", ponto.AtualizacoesSemSentido);
            command.Parameters.AddWithValue("perdas", ponto.PerdasIdentidade);
            command.Parameters.AddWithValue("invisivel", ponto.SegundosInvisivel);
            command.Parameters.AddWithValue("histograma", ponto.HistogramaErroAbsoluto);
            command.Parameters.AddWithValue("expIdentidade", ponto.ExpiradasIdentidade);
            command.Parameters.AddWithValue("expSentido", ponto.ExpiradasSentido);
            command.Parameters.AddWithValue("expTerminal", ponto.ExpiradasTerminal);
            command.Parameters.AddWithValue("expFimServico", ponto.ExpiradasFimServico);
            command.Parameters.AddWithValue("expDesconhecida", ponto.ExpiradasDesconhecida);
            command.Parameters.AddWithValue("histogramaPerda",
                EtaShadowRegua.Normalizar(ponto.HistogramaPerdaIdentidade));
            await command.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    // Poda baldes alem da retencao; roda no flush, barato pela chave primaria.
    public async Task PodarSerieAsync(int retencaoDias, CancellationToken ct)
    {
        await using var command = source.CreateCommand(
            "DELETE FROM \"EtaShadowSerieHora\" WHERE \"HoraInicioUtc\" < now() - make_interval(days => @dias)");
        command.Parameters.AddWithValue("dias", retencaoDias);
        await command.ExecuteNonQueryAsync(ct);
    }

    // Pontos da serie no periodo, com filtro opcional de linha e horizonte.
    // Parametros nulos tipados, como em ListarAsync.
    public async Task<IReadOnlyList<EtaShadowSeriePonto>> ListarSerieAsync(
        DateTimeOffset desdeUtc, CancellationToken ct,
        string? linha = null, string? horizonte = null)
    {
        await using var command = source.CreateCommand("""
            SELECT "HoraInicioUtc","CodigoLinha","Horizonte","Capturadas","SemPrevisao",
                "Fechadas","SemDesfecho","SomaErroSegundos","SomaErroAbsolutoSegundos",
                "Acerto2Min","Acerto5Min","SaltosAcima5Min","ComparacoesSalto",
                "AtualizacoesSemSentido","PerdasIdentidade","SegundosInvisivel",
                "HistogramaErroAbsoluto","ExpiradasIdentidade","ExpiradasSentido",
                "ExpiradasTerminal","ExpiradasFimServico","ExpiradasDesconhecida",
                "HistogramaPerdaIdentidade"
            FROM "EtaShadowSerieHora"
            WHERE "HoraInicioUtc" >= @desde
              AND (@linha IS NULL OR "CodigoLinha" = @linha)
              AND (@horizonte IS NULL OR "Horizonte" = @horizonte)
            ORDER BY "HoraInicioUtc","CodigoLinha","Horizonte"
            LIMIT 20000
            """);
        command.Parameters.AddWithValue("desde", desdeUtc);
        command.Parameters.Add(ParametroTexto("linha", linha));
        command.Parameters.Add(ParametroTexto("horizonte", horizonte));
        var resultado = new List<EtaShadowSeriePonto>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            resultado.Add(new EtaShadowSeriePonto(
                reader.GetFieldValue<DateTimeOffset>(0), reader.GetString(1),
                reader.GetString(2), reader.GetInt64(3), reader.GetInt64(4),
                reader.GetInt64(5), reader.GetInt64(6), reader.GetDouble(7),
                reader.GetDouble(8), reader.GetInt64(9), reader.GetInt64(10),
                reader.GetInt64(11), reader.GetInt64(12), reader.GetInt64(13),
                reader.GetInt64(14), reader.GetDouble(15),
                reader.GetFieldValue<long[]>(16), reader.GetInt64(17),
                reader.GetInt64(18), reader.GetInt64(19), reader.GetInt64(20),
                reader.GetInt64(21), reader.GetFieldValue<long[]>(22)));
        return resultado;
    }

    public async Task<long> TamanhoBytesAsync(CancellationToken ct)
    {
        await using var command = source.CreateCommand(
            "SELECT pg_total_relation_size('\"EtaShadowAgregados\"') + pg_total_relation_size('\"EtaShadowSerieHora\"') + pg_total_relation_size('\"EtaTrechosAgregados\"') + pg_total_relation_size('\"EtaCandidatoSerieDia\"')");
        var valor = await command.ExecuteScalarAsync(ct);
        return valor is long tamanho ? tamanho : 0;
    }

    public async Task<EtaShadowArmazenamento> ArmazenamentoAsync(CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            SELECT pg_total_relation_size('"EtaShadowAgregados"')
                 + pg_total_relation_size('"EtaShadowSerieHora"')
                 + pg_total_relation_size('"EtaTrechosAgregados"')
                 + pg_total_relation_size('"EtaCandidatoSerieDia"') + pg_total_relation_size('"EtaPareadoAgregados"'), count(*),
                extract(epoch FROM max("AtualizadoEmUtc"))
            FROM "EtaShadowAgregados"
            """);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new EtaShadowArmazenamento(
            reader.GetInt64(0), reader.GetInt64(1),
            reader.IsDBNull(2) ? null
                : DateTimeOffset.FromUnixTimeSeconds((long)reader.GetDouble(2)));
    }

    // Filtros opcionais da leitura admin; nulo nao filtra.
    // Metodo padrao e o ETA atual: celulas do candidato e do vies moram na
    // mesma tabela e nunca entram nos totais do atual sem pedido explicito.
    public async Task<IReadOnlyList<EtaShadowCelula>> ListarAsync(CancellationToken ct,
        string? linha = null, string? horizonte = null, string? tipoDia = null,
        string? faixa = null, string metodo = "atual")
    {
        await using var command = source.CreateCommand("""
            SELECT "Metodo","CodigoLinha","Horizonte","TipoDia","Faixa","Capturadas",
                "SemPrevisao","Fechadas","SemDesfecho","SomaErroSegundos",
                "SomaErroAbsolutoSegundos","SomaQuadradosErro","Acerto1Min","Acerto2Min",
                "Acerto5Min","DentroIntervaloIncerteza","SaltosAcima3Min","SaltosAcima5Min",
                "ComparacoesSalto","AtualizacoesSemSentido","PerdasIdentidade","SegundosInvisivel",
                "ExpiradasIdentidade","ExpiradasSentido","ExpiradasTerminal",
                "ExpiradasFimServico","ExpiradasDesconhecida","HistogramaPerdaIdentidade"
            FROM "EtaShadowAgregados"
            WHERE "Metodo" = @metodo
              AND (@linha IS NULL OR "CodigoLinha" = @linha)
              AND (@horizonte IS NULL OR "Horizonte" = @horizonte)
              AND (@tipoDia IS NULL OR "TipoDia" = @tipoDia)
              AND (@faixa IS NULL OR "Faixa" = @faixa)
            ORDER BY "CodigoLinha","Horizonte","TipoDia","Faixa"
            LIMIT 5000
            """);
        // Parametro nulo precisa de tipo declarado: sem isso o Postgres nao
        // infere o tipo no filtro opcional e recusa com 42P08.
        command.Parameters.AddWithValue("metodo", metodo);
        command.Parameters.Add(ParametroTexto("linha", linha));
        command.Parameters.Add(ParametroTexto("horizonte", horizonte));
        command.Parameters.Add(ParametroTexto("tipoDia", tipoDia));
        command.Parameters.Add(ParametroTexto("faixa", faixa));
        var resultado = new List<EtaShadowCelula>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            resultado.Add(new EtaShadowCelula(
                reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4), reader.GetInt64(5),
                reader.GetInt64(6), reader.GetInt64(7), reader.GetInt64(8),
                reader.GetDouble(9), reader.GetDouble(10), reader.GetDouble(11),
                reader.GetInt64(12), reader.GetInt64(13), reader.GetInt64(14),
                reader.GetInt64(15), reader.GetInt64(16), reader.GetInt64(17),
                reader.GetInt64(18), reader.GetInt64(19), reader.GetInt64(20),
                reader.GetDouble(21), reader.GetInt64(22), reader.GetInt64(23),
                reader.GetInt64(24), reader.GetInt64(25), reader.GetInt64(26),
                reader.GetFieldValue<long[]>(27)));
        return resultado;
    }


    // Grava os deltas da tabela de trechos, aditivo como os agregados.
    public async Task GravarTrechosAsync(IReadOnlyList<TrechoAgregado> trechos, CancellationToken ct)
    {
        if (trechos.Count == 0) return;
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        foreach (var trecho in trechos)
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO "EtaTrechosAgregados" (
                    "CodigoLinha","SentidoId","PadraoVersaoId","OcorrenciaOrigemId",
                    "OcorrenciaDestinoId","TipoDia","Faixa","Contagem","SomaSegundos",
                    "SomaQuadradosSegundos","AtualizadoEmUtc")
                VALUES (@linha,@sentido,@versao,@origem,@destino,@tipoDia,@faixa,
                    @contagem,@soma,@somaQuadrados,now())
                ON CONFLICT ("CodigoLinha","SentidoId","PadraoVersaoId",
                    "OcorrenciaOrigemId","OcorrenciaDestinoId","TipoDia","Faixa")
                DO UPDATE SET
                    "Contagem"="EtaTrechosAgregados"."Contagem"+EXCLUDED."Contagem",
                    "SomaSegundos"="EtaTrechosAgregados"."SomaSegundos"+EXCLUDED."SomaSegundos",
                    "SomaQuadradosSegundos"="EtaTrechosAgregados"."SomaQuadradosSegundos"+EXCLUDED."SomaQuadradosSegundos",
                    "AtualizadoEmUtc"=now()
                """, connection, transaction);
            command.Parameters.AddWithValue("linha", trecho.CodigoLinha);
            command.Parameters.AddWithValue("sentido", trecho.SentidoId);
            command.Parameters.AddWithValue("versao", trecho.PadraoVersaoId);
            command.Parameters.AddWithValue("origem", trecho.OcorrenciaOrigemId);
            command.Parameters.AddWithValue("destino", trecho.OcorrenciaDestinoId);
            command.Parameters.AddWithValue("tipoDia", trecho.TipoDia);
            command.Parameters.AddWithValue("faixa", trecho.Faixa);
            command.Parameters.AddWithValue("contagem", trecho.Contagem);
            command.Parameters.AddWithValue("soma", trecho.SomaSegundos);
            command.Parameters.AddWithValue("somaQuadrados", trecho.SomaQuadradosSegundos);
            await command.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    // Tabela de trechos gravada, para o candidato nascer sabendo o que a
    // coleta ja aprendeu antes do restart. Limitada pelo teto de memoria.
    public async Task<IReadOnlyList<TrechoAgregado>> ListarTrechosAsync(
        int limite, CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            SELECT "CodigoLinha","SentidoId","PadraoVersaoId","OcorrenciaOrigemId",
                "OcorrenciaDestinoId","TipoDia","Faixa","Contagem","SomaSegundos",
                "SomaQuadradosSegundos"
            FROM "EtaTrechosAgregados"
            ORDER BY "CodigoLinha","TipoDia","Faixa"
            LIMIT @limite
            """);
        command.Parameters.AddWithValue("limite", limite);
        var resultado = new List<TrechoAgregado>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            resultado.Add(new TrechoAgregado(
                reader.GetString(0), reader.GetGuid(1), reader.GetGuid(2),
                reader.GetGuid(3), reader.GetGuid(4), reader.GetString(5),
                reader.GetString(6), reader.GetInt64(7), reader.GetDouble(8),
                reader.GetDouble(9)));
        return resultado;
    }

    // Todas as celulas tipo de dia x faixa de um sentido numa chamada, para
    // o mapa do painel filtrar sem nova requisicao a cada troca de filtro.
    // Leitura pura sobre o agregado gravado; trecho sem observacao nao vem,
    // porque ausencia e "sem dado", nunca tempo zero. O limite e o teto de
    // celulas da resposta: quem chama pede teto + 1 para saber se truncou.
    // A ordem ja sai pela estrutura (origem, destino, tipo de dia e faixa
    // na ordem do dia), para o corte no teto ser deterministico.
    public async Task<IReadOnlyList<TrechoAgregadoLeitura>> ListarTrechosDoSentidoAsync(
        string codigoLinha, Guid sentidoId, Guid padraoVersaoId, int limite,
        CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            SELECT t."OcorrenciaOrigemId", t."OcorrenciaDestinoId",
                o."ParadaId", d."ParadaId", o."Ordem", d."Ordem",
                o."DistanciaAcumuladaMetros", d."DistanciaAcumuladaMetros",
                o."PosicaoTracado", d."PosicaoTracado", v."ComprimentoMetros",
                t."TipoDia", t."Faixa", t."Contagem", t."SomaSegundos",
                t."SomaQuadradosSegundos", sf."Quantidade"
            FROM "EtaTrechosAgregados" t
            LEFT JOIN "SemaforosTrecho" sf
                ON sf."PadraoVersaoId" = t."PadraoVersaoId"
               AND sf."OcorrenciaOrigemId" = t."OcorrenciaOrigemId"
               AND sf."OcorrenciaDestinoId" = t."OcorrenciaDestinoId"
            LEFT JOIN "OcorrenciasParadasPadroes" o
                ON o."Id" = t."OcorrenciaOrigemId"
               AND o."PadraoVersaoId" = t."PadraoVersaoId"
            LEFT JOIN "OcorrenciasParadasPadroes" d
                ON d."Id" = t."OcorrenciaDestinoId"
               AND d."PadraoVersaoId" = t."PadraoVersaoId"
            LEFT JOIN "PadroesVersoes" v ON v."Id" = t."PadraoVersaoId"
            WHERE upper(t."CodigoLinha") = upper(@linha)
              AND t."SentidoId" = @sentido
              AND t."PadraoVersaoId" = @versao
              AND t."Contagem" > 0
              AND t."SomaSegundos" > 0
            ORDER BY o."Ordem" NULLS LAST, d."Ordem" NULLS LAST,
                CASE t."TipoDia"
                    WHEN 'util' THEN 0 WHEN 'sabado' THEN 1
                    WHEN 'domingo' THEN 2 ELSE 3 END,
                CASE t."Faixa"
                    WHEN 'madrugada' THEN 0 WHEN 'pico_manha' THEN 1
                    WHEN 'manha' THEN 2 WHEN 'tarde' THEN 3
                    WHEN 'pico_tarde' THEN 4 WHEN 'noite' THEN 5 ELSE 6 END,
                t."OcorrenciaOrigemId", t."OcorrenciaDestinoId"
            LIMIT @limite
            """);
        command.Parameters.AddWithValue("linha", codigoLinha);
        command.Parameters.AddWithValue("sentido", sentidoId);
        command.Parameters.AddWithValue("versao", padraoVersaoId);
        command.Parameters.AddWithValue("limite", limite);
        var resultado = new List<TrechoAgregadoLeitura>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            resultado.Add(new TrechoAgregadoLeitura(
                reader.GetGuid(0), reader.GetGuid(1),
                reader.IsDBNull(2) ? null : reader.GetGuid(2),
                reader.IsDBNull(3) ? null : reader.GetGuid(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4),
                reader.IsDBNull(5) ? null : reader.GetInt32(5),
                reader.IsDBNull(6) ? null : reader.GetDouble(6),
                reader.IsDBNull(7) ? null : reader.GetDouble(7),
                reader.IsDBNull(8) ? null : reader.GetDouble(8),
                reader.IsDBNull(9) ? null : reader.GetDouble(9),
                reader.IsDBNull(10) ? null : reader.GetDouble(10),
                reader.GetString(11), reader.GetString(12),
                reader.GetInt64(13), reader.GetDouble(14), reader.GetDouble(15))
            {
                Semaforos = reader.IsDBNull(16) ? null : reader.GetInt32(16)
            });
        return resultado;
    }

    public async Task<TrechosArmazenamento> TrechosArmazenamentoAsync(CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            SELECT count(*),
                count(DISTINCT ("CodigoLinha","SentidoId","PadraoVersaoId",
                    "OcorrenciaOrigemId","OcorrenciaDestinoId")),
                coalesce(sum("Contagem"),0), count(DISTINCT "CodigoLinha"),
                pg_total_relation_size('"EtaTrechosAgregados"')
                    + pg_total_relation_size('"EtaCandidatoSerieDia"') + pg_total_relation_size('"EtaPareadoAgregados"'),
                extract(epoch FROM max("AtualizadoEmUtc"))
            FROM "EtaTrechosAgregados"
            """);
        await using var reader = await command.ExecuteReaderAsync(ct);
        await reader.ReadAsync(ct);
        return new TrechosArmazenamento(
            reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2),
            reader.GetInt64(3), reader.GetInt64(4),
            reader.IsDBNull(5) ? null
                : DateTimeOffset.FromUnixTimeSeconds((long)reader.GetDouble(5)));
    }

    // Grava os deltas da serie por dia do candidato, aditivo.
    public async Task GravarCandidatoDiaAsync(
        IReadOnlyList<EtaCandidatoDiaPonto> pontos, CancellationToken ct)
    {
        if (pontos.Count == 0) return;
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        foreach (var ponto in pontos)
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO "EtaCandidatoSerieDia" (
                    "Dia","Metodo","CodigoLinha","Horizonte","Capturadas","Fechadas",
                    "SemDesfecho","SomaErroSegundos","SomaErroAbsolutoSegundos",
                    "Acerto2Min","Acerto5Min","ComTabela","Fallback","AtualizadoEmUtc")
                VALUES (@dia,@metodo,@linha,@horizonte,@capturadas,@fechadas,
                    @semDesfecho,@somaErro,@somaAbs,@acerto2,@acerto5,@comTabela,
                    @fallback,now())
                ON CONFLICT ("Dia","Metodo","CodigoLinha","Horizonte") DO UPDATE SET
                    "Capturadas"="EtaCandidatoSerieDia"."Capturadas"+EXCLUDED."Capturadas",
                    "Fechadas"="EtaCandidatoSerieDia"."Fechadas"+EXCLUDED."Fechadas",
                    "SemDesfecho"="EtaCandidatoSerieDia"."SemDesfecho"+EXCLUDED."SemDesfecho",
                    "SomaErroSegundos"="EtaCandidatoSerieDia"."SomaErroSegundos"+EXCLUDED."SomaErroSegundos",
                    "SomaErroAbsolutoSegundos"="EtaCandidatoSerieDia"."SomaErroAbsolutoSegundos"+EXCLUDED."SomaErroAbsolutoSegundos",
                    "Acerto2Min"="EtaCandidatoSerieDia"."Acerto2Min"+EXCLUDED."Acerto2Min",
                    "Acerto5Min"="EtaCandidatoSerieDia"."Acerto5Min"+EXCLUDED."Acerto5Min",
                    "ComTabela"="EtaCandidatoSerieDia"."ComTabela"+EXCLUDED."ComTabela",
                    "Fallback"="EtaCandidatoSerieDia"."Fallback"+EXCLUDED."Fallback",
                    "AtualizadoEmUtc"=now()
                """, connection, transaction);
            command.Parameters.AddWithValue("dia", ponto.Dia);
            command.Parameters.AddWithValue("metodo", ponto.Metodo);
            command.Parameters.AddWithValue("linha", ponto.CodigoLinha);
            command.Parameters.AddWithValue("horizonte", ponto.Horizonte);
            command.Parameters.AddWithValue("capturadas", ponto.Capturadas);
            command.Parameters.AddWithValue("fechadas", ponto.Fechadas);
            command.Parameters.AddWithValue("semDesfecho", ponto.SemDesfecho);
            command.Parameters.AddWithValue("somaErro", ponto.SomaErroSegundos);
            command.Parameters.AddWithValue("somaAbs", ponto.SomaErroAbsolutoSegundos);
            command.Parameters.AddWithValue("acerto2", ponto.Acerto2Min);
            command.Parameters.AddWithValue("acerto5", ponto.Acerto5Min);
            command.Parameters.AddWithValue("comTabela", ponto.ComTabela);
            command.Parameters.AddWithValue("fallback", ponto.Fallback);
            await command.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    // Serie por dia da comparacao, com filtro opcional de linha.
    public async Task<IReadOnlyList<EtaCandidatoDiaPonto>> ListarCandidatoDiaAsync(
        DateOnly desde, CancellationToken ct, string? linha = null)
    {
        await using var command = source.CreateCommand("""
            SELECT "Dia","Metodo","CodigoLinha","Horizonte","Capturadas","Fechadas",
                "SemDesfecho","SomaErroSegundos","SomaErroAbsolutoSegundos",
                "Acerto2Min","Acerto5Min","ComTabela","Fallback"
            FROM "EtaCandidatoSerieDia"
            WHERE "Dia" >= @desde
              AND (@linha IS NULL OR "CodigoLinha" = @linha)
            ORDER BY "Dia","Metodo","CodigoLinha","Horizonte"
            LIMIT 20000
            """);
        command.Parameters.AddWithValue("desde", desde);
        command.Parameters.Add(ParametroTexto("linha", linha));
        var resultado = new List<EtaCandidatoDiaPonto>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            resultado.Add(new EtaCandidatoDiaPonto(
                reader.GetFieldValue<DateOnly>(0), reader.GetString(1),
                reader.GetString(2), reader.GetString(3), reader.GetInt64(4),
                reader.GetInt64(5), reader.GetInt64(6), reader.GetDouble(7),
                reader.GetDouble(8), reader.GetInt64(9), reader.GetInt64(10),
                reader.GetInt64(11), reader.GetInt64(12)));
        return resultado;
    }

    // Estrutura das versoes atuais das linhas piloto, para o candidato
    // somar trechos sem consulta no caminho da captura. Poucas milhares de
    // linhas; recarregada pelo worker em cadencia baixa.
    public async Task<IReadOnlyList<EstruturaPadraoTrechos>> CarregarEstruturaPilotoAsync(
        IReadOnlyList<string> codigosLinha, CancellationToken ct)
    {
        if (codigosLinha.Count == 0) return [];
        await using var command = source.CreateCommand("""
            SELECT v."Id", v."ComprimentoMetros", o."Id", o."Ordem",
                o."PosicaoTracado", o."DistanciaAcumuladaMetros"
            FROM "OcorrenciasParadasPadroes" o
            JOIN "PadroesVersoes" v ON v."Id" = o."PadraoVersaoId"
            JOIN "PadroesOperacionais" p ON p."Id" = v."PadraoOperacionalId"
            JOIN "Sentidos" s ON s."Id" = p."SentidoId"
            JOIN "Linhas" l ON l."Id" = s."LinhaId"
            WHERE upper(l."Codigo") = ANY(@codigos)
              AND (p."VersaoAtualId" = v."Id" OR v."PublicadoEmUtc" IS NOT NULL)
            ORDER BY v."Id", o."PosicaoTracado", o."Ordem"
            LIMIT 50000
            """);
        command.Parameters.AddWithValue("codigos",
            codigosLinha.Select(c => c.ToUpperInvariant()).ToArray());
        var porVersao = new Dictionary<Guid, (double Comprimento, List<OcorrenciaEstruturaTrechos> Ocorrencias)>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var versao = reader.GetGuid(0);
            if (!porVersao.TryGetValue(versao, out var entrada))
                porVersao[versao] = entrada = (reader.GetDouble(1), []);
            entrada.Ocorrencias.Add(new OcorrenciaEstruturaTrechos(
                reader.GetGuid(2), reader.GetInt32(3), reader.GetDouble(4),
                reader.GetDouble(5)));
        }
        return porVersao.Select(par => new EstruturaPadraoTrechos(
            par.Key, par.Value.Comprimento, par.Value.Ocorrencias)).ToArray();
    }

    // Grava os deltas pareados, aditivo como os demais agregados.
    public async Task GravarPareadoAsync(
        IReadOnlyList<EtaPareadoPonto> pontos, CancellationToken ct)
    {
        if (pontos.Count == 0) return;
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        foreach (var ponto in pontos)
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO "EtaPareadoAgregados" (
                    "Dia","CodigoLinha","Horizonte","TipoDia","Faixa","Capturadas",
                    "Comparacoes","SemDesfecho",
                    "SomaErroAtual","SomaAbsAtual","Acerto2Atual","Acerto5Atual","VitoriasAtual",
                    "SomaErroCandidato","SomaAbsCandidato","Acerto2Candidato","Acerto5Candidato","VitoriasCandidato",
                    "SomaErroHibrido","SomaAbsHibrido","Acerto2Hibrido","Acerto5Hibrido","VitoriasHibrido",
                    "AtualizadoEmUtc")
                VALUES (@dia,@linha,@horizonte,@tipoDia,@faixa,@capturadas,
                    @comparacoes,@semDesfecho,
                    @somaErroAtual,@somaAbsAtual,@acerto2Atual,@acerto5Atual,@vitoriasAtual,
                    @somaErroCandidato,@somaAbsCandidato,@acerto2Candidato,@acerto5Candidato,@vitoriasCandidato,
                    @somaErroHibrido,@somaAbsHibrido,@acerto2Hibrido,@acerto5Hibrido,@vitoriasHibrido,
                    now())
                ON CONFLICT ("Dia","CodigoLinha","Horizonte","TipoDia","Faixa") DO UPDATE SET
                    "Capturadas"="EtaPareadoAgregados"."Capturadas"+EXCLUDED."Capturadas",
                    "Comparacoes"="EtaPareadoAgregados"."Comparacoes"+EXCLUDED."Comparacoes",
                    "SemDesfecho"="EtaPareadoAgregados"."SemDesfecho"+EXCLUDED."SemDesfecho",
                    "SomaErroAtual"="EtaPareadoAgregados"."SomaErroAtual"+EXCLUDED."SomaErroAtual",
                    "SomaAbsAtual"="EtaPareadoAgregados"."SomaAbsAtual"+EXCLUDED."SomaAbsAtual",
                    "Acerto2Atual"="EtaPareadoAgregados"."Acerto2Atual"+EXCLUDED."Acerto2Atual",
                    "Acerto5Atual"="EtaPareadoAgregados"."Acerto5Atual"+EXCLUDED."Acerto5Atual",
                    "VitoriasAtual"="EtaPareadoAgregados"."VitoriasAtual"+EXCLUDED."VitoriasAtual",
                    "SomaErroCandidato"="EtaPareadoAgregados"."SomaErroCandidato"+EXCLUDED."SomaErroCandidato",
                    "SomaAbsCandidato"="EtaPareadoAgregados"."SomaAbsCandidato"+EXCLUDED."SomaAbsCandidato",
                    "Acerto2Candidato"="EtaPareadoAgregados"."Acerto2Candidato"+EXCLUDED."Acerto2Candidato",
                    "Acerto5Candidato"="EtaPareadoAgregados"."Acerto5Candidato"+EXCLUDED."Acerto5Candidato",
                    "VitoriasCandidato"="EtaPareadoAgregados"."VitoriasCandidato"+EXCLUDED."VitoriasCandidato",
                    "SomaErroHibrido"="EtaPareadoAgregados"."SomaErroHibrido"+EXCLUDED."SomaErroHibrido",
                    "SomaAbsHibrido"="EtaPareadoAgregados"."SomaAbsHibrido"+EXCLUDED."SomaAbsHibrido",
                    "Acerto2Hibrido"="EtaPareadoAgregados"."Acerto2Hibrido"+EXCLUDED."Acerto2Hibrido",
                    "Acerto5Hibrido"="EtaPareadoAgregados"."Acerto5Hibrido"+EXCLUDED."Acerto5Hibrido",
                    "VitoriasHibrido"="EtaPareadoAgregados"."VitoriasHibrido"+EXCLUDED."VitoriasHibrido",
                    "AtualizadoEmUtc"=now()
                """, connection, transaction);
            command.Parameters.AddWithValue("dia", ponto.Dia);
            command.Parameters.AddWithValue("linha", ponto.CodigoLinha);
            command.Parameters.AddWithValue("horizonte", ponto.Horizonte);
            command.Parameters.AddWithValue("tipoDia", ponto.TipoDia);
            command.Parameters.AddWithValue("faixa", ponto.Faixa);
            command.Parameters.AddWithValue("capturadas", ponto.Capturadas);
            command.Parameters.AddWithValue("comparacoes", ponto.Comparacoes);
            command.Parameters.AddWithValue("semDesfecho", ponto.SemDesfecho);
            command.Parameters.AddWithValue("somaErroAtual", ponto.SomaErroAtual);
            command.Parameters.AddWithValue("somaAbsAtual", ponto.SomaAbsAtual);
            command.Parameters.AddWithValue("acerto2Atual", ponto.Acerto2Atual);
            command.Parameters.AddWithValue("acerto5Atual", ponto.Acerto5Atual);
            command.Parameters.AddWithValue("vitoriasAtual", ponto.VitoriasAtual);
            command.Parameters.AddWithValue("somaErroCandidato", ponto.SomaErroCandidato);
            command.Parameters.AddWithValue("somaAbsCandidato", ponto.SomaAbsCandidato);
            command.Parameters.AddWithValue("acerto2Candidato", ponto.Acerto2Candidato);
            command.Parameters.AddWithValue("acerto5Candidato", ponto.Acerto5Candidato);
            command.Parameters.AddWithValue("vitoriasCandidato", ponto.VitoriasCandidato);
            command.Parameters.AddWithValue("somaErroHibrido", ponto.SomaErroHibrido);
            command.Parameters.AddWithValue("somaAbsHibrido", ponto.SomaAbsHibrido);
            command.Parameters.AddWithValue("acerto2Hibrido", ponto.Acerto2Hibrido);
            command.Parameters.AddWithValue("acerto5Hibrido", ponto.Acerto5Hibrido);
            command.Parameters.AddWithValue("vitoriasHibrido", ponto.VitoriasHibrido);
            await command.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
    }

    // Poda pareado alem da retencao, no mesmo flush da serie.
    public async Task PodarPareadoAsync(int retencaoDias, CancellationToken ct)
    {
        await using var command = source.CreateCommand(
            "DELETE FROM \"EtaPareadoAgregados\" WHERE \"Dia\" < (now() AT TIME ZONE 'America/Sao_Paulo')::date - @dias");
        command.Parameters.AddWithValue("dias", retencaoDias);
        await command.ExecuteNonQueryAsync(ct);
    }

    // Agregados pareados desde o dia, filtro opcional de linha.
    public async Task<IReadOnlyList<EtaPareadoPonto>> ListarPareadoAsync(
        DateOnly desde, CancellationToken ct, string? linha = null)
    {
        await using var command = source.CreateCommand("""
            SELECT "Dia","CodigoLinha","Horizonte","TipoDia","Faixa","Capturadas",
                "Comparacoes","SemDesfecho",
                "SomaErroAtual","SomaAbsAtual","Acerto2Atual","Acerto5Atual","VitoriasAtual",
                "SomaErroCandidato","SomaAbsCandidato","Acerto2Candidato","Acerto5Candidato","VitoriasCandidato",
                "SomaErroHibrido","SomaAbsHibrido","Acerto2Hibrido","Acerto5Hibrido","VitoriasHibrido"
            FROM "EtaPareadoAgregados"
            WHERE "Dia" >= @desde
              AND (@linha IS NULL OR upper("CodigoLinha") = upper(@linha))
            ORDER BY "Dia","CodigoLinha","Horizonte","Faixa"
            LIMIT 20000
            """);
        command.Parameters.AddWithValue("desde", desde);
        command.Parameters.Add(ParametroTexto("linha", linha));
        var resultado = new List<EtaPareadoPonto>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            resultado.Add(new EtaPareadoPonto(
                reader.GetFieldValue<DateOnly>(0), reader.GetString(1),
                reader.GetString(2), reader.GetString(3), reader.GetString(4),
                reader.GetInt64(5), reader.GetInt64(6), reader.GetInt64(7),
                reader.GetDouble(8), reader.GetDouble(9), reader.GetInt64(10),
                reader.GetInt64(11), reader.GetInt64(12),
                reader.GetDouble(13), reader.GetDouble(14), reader.GetInt64(15),
                reader.GetInt64(16), reader.GetInt64(17),
                reader.GetDouble(18), reader.GetDouble(19), reader.GetInt64(20),
                reader.GetInt64(21), reader.GetInt64(22)));
        return resultado;
    }

    private static NpgsqlParameter ParametroTexto(string nome, string? valor) => new()
    {
        ParameterName = nome,
        NpgsqlDbType = NpgsqlDbType.Varchar,
        DbType = DbType.String,
        Value = (object?)valor ?? DBNull.Value,
    };
}
