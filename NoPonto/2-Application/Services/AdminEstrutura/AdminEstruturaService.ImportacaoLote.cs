using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using NoPonto.Application.DTOs.EstruturaAdmin;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.AdminEstrutura;

// Importacao em lote protegido do painel admin: auditoria de tracado,
// semaforos por trecho e POIs gerados offline. O lote nasce em
// staging com relatorio de validacao e so grava no aplicar, em uma
// transacao. Nada baixa fonte externa em request e nao ha endpoint
// aberto: tudo sob /admin, atras da chave ou da sessao do painel.
public sealed partial class AdminEstruturaService
{
    // Teto do payload guardado em staging: o lote inicial de POIs e
    // semaforos cabe folgado e o servidor caseiro nao guarda arquivo
    // sem limite no banco.
    internal const int TetoPayloadLoteBytes = 16 * 1024 * 1024;
    internal const int TetoItensLote = 100_000;

    public async Task<LoteImportacaoAdminResposta> CriarLoteImportacaoAsync(
        NovoLoteImportacaoAdminRequest body, string? ator, CancellationToken ct = default)
    {
        var tipo = TiposImportacaoLoteAdmin.Normalizar(body.Tipo)
            ?? throw Erro(400,
                "tipo deve ser AUDITORIA_TRACADO, SEMAFOROS ou POIS.", "tipo_lote_invalido");
        if (body.Payload.ValueKind != JsonValueKind.Object)
            throw Erro(400, "payload deve ser um objeto JSON.", "payload_invalido");
        var payloadTexto = body.Payload.GetRawText();
        if (Encoding.UTF8.GetByteCount(payloadTexto) > TetoPayloadLoteBytes)
            throw Erro(413,
                $"payload passa do teto de {TetoPayloadLoteBytes / 1024 / 1024} MB do lote.",
                "payload_grande");
        var hash = HashTexto(payloadTexto);
        var existente = await db.ImportacoesLoteAdmin.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Tipo == tipo && x.ConteudoHash == hash, ct);
        if (existente is not null)
            return RespostaLote(existente, jaExistia: true);

        var relatorio = await ValidarLoteAsync(tipo, body.Payload, ct);
        var lote = new ImportacaoLoteAdmin
        {
            Id = Guid.NewGuid(),
            Tipo = tipo,
            Status = StatusImportacaoLoteAdmin.Pendente,
            ConteudoHash = hash,
            Payload = payloadTexto,
            Relatorio = JsonSerializer.Serialize(relatorio),
            CriadoPor = ValidarAtor(ator),
            CriadoEmUtc = _clock.GetUtcNow()
        };
        db.ImportacoesLoteAdmin.Add(lote);
        await db.SaveChangesAsync(ct);
        return RespostaLote(lote, jaExistia: false);
    }

    public async Task<LoteImportacaoAdminResposta> BuscarLoteImportacaoAsync(
        Guid loteId, CancellationToken ct = default)
    {
        var lote = await db.ImportacoesLoteAdmin.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == loteId, ct)
            ?? throw Erro(404, "Lote de importação não encontrado.", "lote_nao_encontrado");
        return RespostaLote(lote, jaExistia: false);
    }

    public async Task<LoteImportacaoAdminResposta> AplicarLoteImportacaoAsync(
        Guid loteId, string? ator, CancellationToken ct = default)
    {
        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        var lote = await db.ImportacoesLoteAdmin
            .FromSqlInterpolated(
                $"SELECT * FROM \"ImportacoesLoteAdmin\" WHERE \"Id\" = {loteId} FOR UPDATE")
            .SingleOrDefaultAsync(ct)
            ?? throw Erro(404, "Lote de importação não encontrado.", "lote_nao_encontrado");
        if (lote.Status == StatusImportacaoLoteAdmin.Aplicado)
            return RespostaLote(lote, jaExistia: true);
        if (lote.Status != StatusImportacaoLoteAdmin.Pendente)
            throw Erro(409, "Lote descartado não aplica; crie um lote novo.",
                "lote_descartado");

        using var documento = JsonDocument.Parse(lote.Payload);
        var agora = _clock.GetUtcNow();
        var relatorio = lote.Tipo switch
        {
            TiposImportacaoLoteAdmin.AuditoriaTracado =>
                await AplicarLoteAuditoriaAsync(documento.RootElement, lote, agora, ct),
            TiposImportacaoLoteAdmin.Semaforos =>
                await AplicarLoteSemaforosAsync(documento.RootElement, agora, ct),
            _ => await AplicarLotePoisAsync(documento.RootElement, agora, ct)
        };
        lote.Status = StatusImportacaoLoteAdmin.Aplicado;
        lote.AplicadoEmUtc = agora;
        lote.AplicadoPor = ValidarAtor(ator);
        lote.Relatorio = JsonSerializer.Serialize(relatorio);
        db.AuditoriaAdminEstrutura.Add(new AuditoriaAdminEstrutura
        {
            Id = Guid.NewGuid(),
            CriadoEmUtc = agora,
            Ator = ValidarAtor(ator),
            Acao = AcoesAuditoriaAdminEstrutura.ImportacaoLoteAplicada,
            EntidadeTipo = "IMPORTACAO_LOTE",
            EntidadeId = lote.Id,
            Depois = lote.Relatorio,
            Justificativa = $"Lote {lote.Tipo} aplicado pelo painel admin."
        });
        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);
        return RespostaLote(lote, jaExistia: false);
    }

    public async Task<LoteImportacaoAdminResposta> DescartarLoteImportacaoAsync(
        Guid loteId, string? ator, CancellationToken ct = default)
    {
        var lote = await db.ImportacoesLoteAdmin
            .SingleOrDefaultAsync(x => x.Id == loteId, ct)
            ?? throw Erro(404, "Lote de importação não encontrado.", "lote_nao_encontrado");
        if (lote.Status == StatusImportacaoLoteAdmin.Aplicado)
            throw Erro(409, "Lote já aplicado não descarta.", "lote_aplicado");
        lote.Status = StatusImportacaoLoteAdmin.Descartado;
        await db.SaveChangesAsync(ct);
        return RespostaLote(lote, jaExistia: false);
    }

    private static LoteImportacaoAdminResposta RespostaLote(
        ImportacaoLoteAdmin lote, bool jaExistia) => new(
        lote.Id, lote.Tipo, lote.Status, lote.ConteudoHash,
        JsonDocument.Parse(lote.Relatorio).RootElement.Clone(),
        lote.CriadoPor, lote.CriadoEmUtc, lote.AplicadoEmUtc, lote.AplicadoPor,
        jaExistia);

    internal static string HashTexto(string texto) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(texto)))
            .ToLowerInvariant();

    // Validacao do staging: conta itens, nomeia os problemas de forma
    // e confere referencias que da para conferir sem gravar. O aplicar
    // revalida tudo dentro da transacao, porque a estrutura pode ter
    // mudado entre criar e aplicar.
    private async Task<object> ValidarLoteAsync(
        string tipo, JsonElement payload, CancellationToken ct)
    {
        var erros = new List<string>();
        var itens = ItensDoLote(tipo, payload, erros);
        if (itens.Count > TetoItensLote)
            erros.Add($"lote com {itens.Count} itens passa do teto de {TetoItensLote}.");
        var referencias = tipo switch
        {
            TiposImportacaoLoteAdmin.AuditoriaTracado =>
                await ConferirVersoesAsync(itens, ct),
            TiposImportacaoLoteAdmin.Semaforos =>
                await ConferirTrechosSemaforoAsync(itens, ct),
            _ => ConferirPois(itens)
        };
        erros.AddRange(referencias.Erros);
        return new
        {
            tipo,
            totalItens = itens.Count,
            validos = referencias.Validos,
            ignorados = referencias.Ignorados,
            erros = erros.Take(50).ToArray(),
            totalErros = erros.Count
        };
    }

    private sealed record ConferenciaLote(int Validos, int Ignorados, List<string> Erros);

    private static IReadOnlyList<JsonElement> ItensDoLote(
        string tipo, JsonElement payload, List<string> erros)
    {
        var campo = tipo switch
        {
            TiposImportacaoLoteAdmin.AuditoriaTracado => "problemas",
            TiposImportacaoLoteAdmin.Semaforos => "trechos",
            _ => "pois"
        };
        var itens = new List<JsonElement>();
        if (payload.TryGetProperty(campo, out var lista)
            && lista.ValueKind == JsonValueKind.Array)
            itens.AddRange(lista.EnumerateArray());
        // Auditoria aceita as duas listas da varredura no mesmo lote:
        // a principal (fora da rua) e a complementar (janela-atalho).
        if (tipo == TiposImportacaoLoteAdmin.AuditoriaTracado
            && payload.TryGetProperty("problemasComplementares", out var complementares)
            && complementares.ValueKind == JsonValueKind.Array)
            itens.AddRange(complementares.EnumerateArray());
        if (itens.Count == 0)
            erros.Add($"payload sem a lista '{campo}'.");
        return itens;
    }

    private async Task<ConferenciaLote> ConferirVersoesAsync(
        IReadOnlyList<JsonElement> itens, CancellationToken ct)
    {
        var erros = new List<string>();
        var versaoIds = new HashSet<Guid>();
        var validos = 0;
        foreach (var item in itens)
        {
            if (GuidDoItem(item, "padraoVersaoId") is { } versaoId)
            {
                versaoIds.Add(versaoId);
                validos++;
            }
            else erros.Add("problema sem padraoVersaoId valido.");
            if (TextoDoItem(item, "gravidade") is not null
                && GravidadesProblemaTracado.Normalizar(TextoDoItem(item, "gravidade")) is null)
                erros.Add("problema com gravidade fora de forte/medio/detalhe.");
            if (ClassesProblemaTracado.Normalizar(TextoDoItem(item, "classe")) is null)
                erros.Add("problema com classe fora de fora-da-rua/corte-provavel/sem-conexao-na-malha.");
        }
        var existentes = await db.PadroesVersoes.AsNoTracking()
            .Where(x => versaoIds.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct);
        var faltando = versaoIds.Except(existentes).ToArray();
        if (faltando.Length > 0)
            erros.Add($"{faltando.Length} padraoVersaoId do lote nao existem na estrutura.");
        return new ConferenciaLote(validos, itens.Count - validos, erros);
    }

    private async Task<ConferenciaLote> ConferirTrechosSemaforoAsync(
        IReadOnlyList<JsonElement> itens, CancellationToken ct)
    {
        var erros = new List<string>();
        var comIds = itens.Count(x => GuidDoItem(x, "padraoVersaoId") is not null);
        var porOrdem = itens.Count - comIds;
        var versaoIds = itens.Select(x => GuidDoItem(x, "padraoVersaoId"))
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
        var existentes = await db.PadroesVersoes.AsNoTracking()
            .Where(x => versaoIds.Contains(x.Id)).CountAsync(ct);
        if (existentes < versaoIds.Length)
            erros.Add($"{versaoIds.Length - existentes} padraoVersaoId do lote nao existem.");
        if (itens.Any(x => NumeroDoItem(x, "quantidade", "semaforos") is null or < 0))
            erros.Add("trecho sem quantidade de semaforos valida.");
        return new ConferenciaLote(itens.Count, 0, erros);
    }

    private static ConferenciaLote ConferirPois(IReadOnlyList<JsonElement> itens)
    {
        var erros = new List<string>();
        var validos = 0;
        var ignorados = 0;
        foreach (var item in itens)
        {
            if (CategoriasPoi.Buscar(TextoDoItem(item, "categoria")) is null)
            {
                ignorados++;
                continue;
            }
            if (string.IsNullOrWhiteSpace(TextoDoItem(item, "nome"))
                || NumeroDoItem(item, "latitude", "lat") is null
                || NumeroDoItem(item, "longitude", "lon") is null
                || TextoDoItem(item, "osmTipo") is null
                || NumeroDoItem(item, "osmId") is null)
            {
                ignorados++;
                continue;
            }
            validos++;
        }
        if (ignorados > 0)
            erros.Add($"{ignorados} POIs fora das categorias fechadas ou sem nome/origem OSM serao ignorados.");
        return new ConferenciaLote(validos, ignorados, erros);
    }

    // ---------- Aplicacao: auditoria de tracado ----------

    private async Task<object> AplicarLoteAuditoriaAsync(
        JsonElement payload, ImportacaoLoteAdmin lote, DateTimeOffset agora,
        CancellationToken ct)
    {
        var erros = new List<string>();
        var itens = ItensDoLote(TiposImportacaoLoteAdmin.AuditoriaTracado, payload, erros);
        if (itens.Count > TetoItensLote)
            throw Erro(413, $"lote passa do teto de {TetoItensLote} itens.", "lote_grande");
        var fonte = TextoDoItem(payload, "fonte") ?? "OpenStreetMap (varredura offline)";
        var criterio = TextoDoItem(payload, "criterio") ?? "trecho fora da rua mais proxima";
        var geradoEm = DataDoItem(payload, "geradoEm") ?? agora;

        var execucao = await db.AuditoriaTracadoExecucoes
            .SingleOrDefaultAsync(x => x.ConteudoHash == lote.ConteudoHash, ct);
        var execucaoNova = execucao is null;
        execucao ??= new AuditoriaTracadoExecucao
        {
            Id = Guid.NewGuid(),
            GeradoEmUtc = geradoEm,
            ImportadoEmUtc = agora,
            Fonte = Cortar(fonte, 160),
            Criterio = Cortar(criterio, 1000),
            ConteudoHash = lote.ConteudoHash
        };
        if (execucaoNova) db.AuditoriaTracadoExecucoes.Add(execucao);

        var versaoIds = itens.Select(x => GuidDoItem(x, "padraoVersaoId"))
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
        var versoesExistentes = (await db.PadroesVersoes.AsNoTracking()
            .Where(x => versaoIds.Contains(x.Id)).Select(x => x.Id).ToListAsync(ct))
            .ToHashSet();
        var existentes = await db.AuditoriaTracadoProblemas
            .Where(x => versaoIds.Contains(x.PadraoVersaoId)).ToListAsync(ct);
        var porChave = existentes.ToDictionary(x => (x.PadraoVersaoId, x.Hash));

        int criados = 0, atualizados = 0, ignorados = 0;
        int semGeometriaTrecho = 0, semGeometriaRuaSugerida = 0;
        foreach (var item in itens)
        {
            var versaoId = GuidDoItem(item, "padraoVersaoId");
            var classe = ClassesProblemaTracado.Normalizar(TextoDoItem(item, "classe"));
            var razao = NumeroDoItem(item, "razao", "razaoCaminhoMalha");
            var excesso = NumeroDoItem(item, "excessoMetros");
            var distanciaMaxima = NumeroDoItem(item,
                "distanciaMaximaMetros", "distMaxRuaMetros") ?? 0;
            var gravidade = GravidadesProblemaTracado.Normalizar(
                    TextoDoItem(item, "gravidade"))
                ?? GravidadeDerivada(classe?.Classe, distanciaMaxima, razao, excesso);
            var centroLat = NumeroDoItem(item, "centroLatitude", "centroLat");
            var centroLon = NumeroDoItem(item, "centroLongitude", "centroLon");
            if (versaoId is null || !versoesExistentes.Contains(versaoId.Value)
                || classe is null || centroLat is null || centroLon is null)
            {
                ignorados++;
                continue;
            }
            var inicio = NumeroDoItem(item, "inicioMetros") ?? 0;
            var fim = NumeroDoItem(item, "fimMetros") ?? inicio;
            var hash = HashProblemaTracado(versaoId.Value, inicio, fim,
                centroLat.Value, centroLon.Value, classe.Value.Classe);
            if (!porChave.TryGetValue((versaoId.Value, hash), out var problema))
            {
                problema = new AuditoriaTracadoProblema
                {
                    Id = Guid.NewGuid(),
                    PadraoVersaoId = versaoId.Value,
                    Hash = hash,
                    Status = StatusProblemaTracado.Aberto,
                    CriadoEmUtc = agora
                };
                db.AuditoriaTracadoProblemas.Add(problema);
                porChave[(versaoId.Value, hash)] = problema;
                criados++;
            }
            else atualizados++;
            // Reimportar atualiza a medicao e aponta para a execucao
            // nova, mas nao mexe em status/aceite: decisao do painel
            // vence a varredura repetida do mesmo tracado.
            problema.ExecucaoId = execucao.Id;
            problema.Gravidade = gravidade;
            problema.NivelGravidade = GravidadesProblemaTracado.Nivel(gravidade);
            problema.Classe = classe.Value.Classe;
            problema.JaForaDoDetalhe = classe.Value.JaForaDoDetalhe
                || (BooleanoDoItem(item, "jaForaDoDetalhe") ?? false);
            problema.RazaoCaminhoMalha = razao;
            problema.ExcessoMetros = excesso;
            problema.DesvioDaRotaMetros = NumeroDoItem(item, "desvioDaRotaMetros");
            problema.CaminhoRuaMetros = NumeroDoItem(item, "caminhoRuaMetros");
            problema.SemRotaAteTeto = BooleanoDoItem(item, "semRotaAteTeto") ?? false;
            problema.FracaoTransicao = NumeroDoItem(item, "fracaoTransicao") is { } fracao
                ? Math.Clamp(fracao, 0, 1) : null;
            problema.ProvavelTransicaoTerminal =
                BooleanoDoItem(item, "provavelTransicaoTerminal") ?? false;
            problema.ProvavelTunel = BooleanoDoItem(item, "provavelTunel") ?? false;
            problema.LocalChave = ClassesProblemaTracado.LocalChaveDe(
                centroLat.Value, centroLon.Value);
            problema.DistanciaMaximaMetros = distanciaMaxima;
            problema.DistanciaMediaMetros = NumeroDoItem(item,
                "distanciaMediaMetros", "distMediaRuaMetros") ?? 0;
            problema.ExtensaoMetros = NumeroDoItem(item, "extensaoMetros") ?? 0;
            problema.InicioMetros = inicio;
            problema.FimMetros = Math.Max(fim, inicio);
            problema.Score = NumeroDoItem(item, "score")
                ?? problema.ExtensaoMetros * Math.Min(problema.DistanciaMaximaMetros, 200);
            problema.Centro = Ponto(centroLon.Value, centroLat.Value);
            problema.PiorPonto = Ponto(
                NumeroDoItem(item, "piorLongitude", "piorLon") ?? centroLon.Value,
                NumeroDoItem(item, "piorLatitude", "piorLat") ?? centroLat.Value);
            // Item sem geometria nao e erro: o detalhe deriva o trecho
            // do desenho da versao. O relatorio conta quantos vieram
            // sem, para a varredura nao passar despercebida de novo.
            problema.GeometriaTrecho = LinhaDoItem(item, "geometriaTrecho");
            if (problema.GeometriaTrecho is null) semGeometriaTrecho++;
            problema.GeometriaRuaSugerida = LinhaDoItem(item, "geometriaRuaSugerida");
            if (problema.GeometriaRuaSugerida is null) semGeometriaRuaSugerida++;
            problema.RuaMaisProxima = CortarOuNulo(
                TextoDoItem(item, "ruaMaisProxima") ?? ViasDaRotaDoItem(item), 240);
            problema.TipoRuaMaisProxima =
                CortarOuNulo(TextoDoItem(item, "tipoRuaMaisProxima"), 60);
            problema.ProvavelViaInterna = BooleanoDoItem(item, "provavelViaInterna") ?? false;
            problema.FracaoViaInterna = Math.Clamp(
                NumeroDoItem(item, "fracaoViaInterna") ?? 0, 0, 1);
            (problema.ParadaAnteriorId, problema.ParadaAnteriorNome,
                problema.ParadaAnteriorOrdem) = ParadaVizinhaDoItem(item, "paradaAnterior");
            (problema.ParadaSeguinteId, problema.ParadaSeguinteNome,
                problema.ParadaSeguinteOrdem) = ParadaVizinhaDoItem(item, "paradaSeguinte");
            problema.AtualizadoEmUtc = agora;
        }
        var relatorio = new
        {
            tipo = TiposImportacaoLoteAdmin.AuditoriaTracado,
            execucaoId = execucao.Id,
            execucaoNova,
            totalItens = itens.Count,
            criados,
            atualizados,
            ignorados,
            semGeometriaTrecho,
            semGeometriaRuaSugerida
        };
        execucao.Relatorio = JsonSerializer.Serialize(relatorio);
        return relatorio;
    }

    // Identidade do problema dentro da versao: posicao no tracado e
    // centro arredondados, estavel entre varreduras do mesmo desenho.
    // Gravidade da lista complementar, que nao traz gravidade: corte
    // com razao ou excesso grandes e forte mesmo colado na rua, porque
    // e o atalho que a rua nao permite. Sem conexao na malha fica no
    // meio ate conferir se e tunel/terminal ou desenho.
    internal static string GravidadeDerivada(
        string? classe, double distanciaMaximaMetros, double? razao, double? excesso)
    {
        if (distanciaMaximaMetros > 40) return GravidadesProblemaTracado.Forte;
        if (classe == ClassesProblemaTracado.CorteProvavel
            && (razao >= 2 || excesso >= 100)) return GravidadesProblemaTracado.Forte;
        if (distanciaMaximaMetros > 15
            || classe == ClassesProblemaTracado.SemConexaoNaMalha
            || razao >= 1.5 || excesso >= 60) return GravidadesProblemaTracado.Medio;
        return GravidadesProblemaTracado.Detalhe;
    }

    private static string? ViasDaRotaDoItem(JsonElement item)
    {
        if (!item.TryGetProperty("viasRota", out var vias)
            || vias.ValueKind != JsonValueKind.Array)
            return null;
        var nomes = vias.EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString()!).Where(x => !x.Contains('_'))
            .Distinct().ToArray();
        return nomes.Length == 0 ? null : string.Join(", ", nomes);
    }

    internal static string HashProblemaTracado(
        Guid padraoVersaoId, double inicioMetros, double fimMetros,
        double centroLatitude, double centroLongitude,
        string classe = ClassesProblemaTracado.ForaDaRua)
    {
        static string D(double valor, string formato) =>
            valor.ToString(formato, CultureInfo.InvariantCulture);
        return HashTexto(string.Join("|", padraoVersaoId, classe,
            D(Math.Round(inicioMetros / 10) * 10, "0"),
            D(Math.Round(fimMetros / 10) * 10, "0"),
            D(Math.Round(centroLatitude, 5), "0.00000"),
            D(Math.Round(centroLongitude, 5), "0.00000")));
    }

    private static (Guid?, string?, int?) ParadaVizinhaDoItem(JsonElement item, string campo)
    {
        if (!item.TryGetProperty(campo, out var parada)
            || parada.ValueKind != JsonValueKind.Object)
            return (null, null, null);
        return (GuidDoItem(parada, "paradaId"),
            CortarOuNulo(TextoDoItem(parada, "nome"), 240),
            (int?)NumeroDoItem(parada, "ordem"));
    }

    // ---------- Aplicacao: semaforos por trecho ----------

    private async Task<object> AplicarLoteSemaforosAsync(
        JsonElement payload, DateTimeOffset agora, CancellationToken ct)
    {
        var erros = new List<string>();
        var itens = ItensDoLote(TiposImportacaoLoteAdmin.Semaforos, payload, erros);
        if (itens.Count > TetoItensLote)
            throw Erro(413, $"lote passa do teto de {TetoItensLote} itens.", "lote_grande");
        var fonte = Cortar(
            TextoDoItem(payload, "fonte") ?? "OpenStreetMap (varredura offline)", 160);

        // Trecho por ids entra direto; trecho por linha/sentido/ordem
        // resolve contra a versao atual, que e o desenho da planilha
        // da varredura. Ambiguidade (mais de um padrao atual com a
        // mesma ordem) ignora o item em vez de chutar.
        var resolvidos = new List<(Guid VersaoId, Guid OrigemId, Guid DestinoId, int Qtd)>();
        var porOrdem = new List<JsonElement>();
        var ignorados = 0;
        foreach (var item in itens)
        {
            var quantidade = NumeroDoItem(item, "quantidade", "semaforos");
            if (quantidade is null or < 0)
            {
                ignorados++;
                continue;
            }
            var versaoId = GuidDoItem(item, "padraoVersaoId");
            var origemId = GuidDoItem(item, "ocorrenciaOrigemId");
            var destinoId = GuidDoItem(item, "ocorrenciaDestinoId");
            if (versaoId is not null && origemId is not null && destinoId is not null)
                resolvidos.Add((versaoId.Value, origemId.Value, destinoId.Value,
                    (int)quantidade.Value));
            else porOrdem.Add(item);
        }
        if (porOrdem.Count > 0)
        {
            var codigos = porOrdem.Select(x => TextoDoItem(x, "linha", "codigoLinha"))
                .Where(x => x is not null).Select(x => x!)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var ocorrencias = await db.OcorrenciasParadasPadroes.AsNoTracking()
                .Where(o => o.PadraoVersao.PadraoOperacional.VersaoAtualId == o.PadraoVersaoId
                    && codigos.Contains(o.PadraoVersao.PadraoOperacional.Sentido.Linha.Codigo))
                .Select(o => new
                {
                    Codigo = o.PadraoVersao.PadraoOperacional.Sentido.Linha.Codigo,
                    Sentido = o.PadraoVersao.PadraoOperacional.Sentido.Nome,
                    o.PadraoVersaoId,
                    o.Id,
                    o.Ordem
                }).ToListAsync(ct);
            var indice = ocorrencias
                .GroupBy(o => (o.Codigo.ToUpperInvariant(), o.Sentido.ToUpperInvariant(), o.Ordem))
                .ToDictionary(g => g.Key, g => g.ToArray());
            foreach (var item in porOrdem)
            {
                var codigo = TextoDoItem(item, "linha", "codigoLinha");
                var sentido = TextoDoItem(item, "sentido");
                var ordemDe = NumeroDoItem(item, "ordemDe", "ordemOrigem");
                var ordemAte = NumeroDoItem(item, "ordemAte", "ordemDestino");
                var quantidade = NumeroDoItem(item, "quantidade", "semaforos")!.Value;
                if (codigo is null || sentido is null || ordemDe is null || ordemAte is null
                    || !indice.TryGetValue((codigo.ToUpperInvariant(),
                        sentido.ToUpperInvariant(), (int)ordemDe.Value), out var origens)
                    || !indice.TryGetValue((codigo.ToUpperInvariant(),
                        sentido.ToUpperInvariant(), (int)ordemAte.Value), out var destinos)
                    || origens.Length != 1 || destinos.Length != 1
                    || origens[0].PadraoVersaoId != destinos[0].PadraoVersaoId)
                {
                    ignorados++;
                    continue;
                }
                resolvidos.Add((origens[0].PadraoVersaoId, origens[0].Id, destinos[0].Id,
                    (int)quantidade));
            }
        }

        // Confere as ocorrencias antes de gravar: FK quebrada no meio
        // do lote nao pode derrubar a transacao inteira sem relatorio.
        var ocorrenciaIds = resolvidos
            .SelectMany(x => new[] { x.OrigemId, x.DestinoId }).Distinct().ToArray();
        var ocorrenciasValidas = (await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => ocorrenciaIds.Contains(x.Id))
            .Select(x => new { x.Id, x.PadraoVersaoId }).ToListAsync(ct))
            .ToDictionary(x => x.Id, x => x.PadraoVersaoId);
        var versaoIds = resolvidos.Select(x => x.VersaoId).Distinct().ToArray();
        var existentes = await db.SemaforosTrecho
            .Where(x => versaoIds.Contains(x.PadraoVersaoId)).ToListAsync(ct);
        var porChave = existentes.ToDictionary(
            x => (x.PadraoVersaoId, x.OcorrenciaOrigemId, x.OcorrenciaDestinoId));
        int criados = 0, atualizados = 0;
        foreach (var trecho in resolvidos)
        {
            if (!ocorrenciasValidas.TryGetValue(trecho.OrigemId, out var versaoOrigem)
                || versaoOrigem != trecho.VersaoId
                || !ocorrenciasValidas.TryGetValue(trecho.DestinoId, out var versaoDestino)
                || versaoDestino != trecho.VersaoId)
            {
                ignorados++;
                continue;
            }
            var chave = (trecho.VersaoId, trecho.OrigemId, trecho.DestinoId);
            if (!porChave.TryGetValue(chave, out var registro))
            {
                registro = new SemaforoTrecho
                {
                    PadraoVersaoId = trecho.VersaoId,
                    OcorrenciaOrigemId = trecho.OrigemId,
                    OcorrenciaDestinoId = trecho.DestinoId
                };
                db.SemaforosTrecho.Add(registro);
                porChave[chave] = registro;
                criados++;
            }
            else atualizados++;
            registro.Quantidade = trecho.Qtd;
            registro.Fonte = fonte;
            registro.AtualizadoEmUtc = agora;
        }
        return new
        {
            tipo = TiposImportacaoLoteAdmin.Semaforos,
            totalItens = itens.Count,
            criados,
            atualizados,
            ignorados,
            comSemaforo = resolvidos.Count(x => x.Qtd > 0)
        };
    }

    // ---------- Aplicacao: POIs ----------

    private async Task<object> AplicarLotePoisAsync(
        JsonElement payload, DateTimeOffset agora, CancellationToken ct)
    {
        var erros = new List<string>();
        var itens = ItensDoLote(TiposImportacaoLoteAdmin.Pois, payload, erros);
        if (itens.Count > TetoItensLote)
            throw Erro(413, $"lote passa do teto de {TetoItensLote} itens.", "lote_grande");
        // Lote completo marca quem sumiu da fonte como candidato a
        // remocao; lote parcial nao marca ninguem.
        var loteCompleto = BooleanoDoItem(payload, "completo") ?? false;

        var existentes = await db.Pois
            .Where(x => x.OsmTipo != null && x.OsmId != null).ToListAsync(ct);
        var porOsm = existentes.ToDictionary(x => (x.OsmTipo!, x.OsmId!.Value));
        var vistos = new HashSet<(string, long)>();
        int criados = 0, atualizados = 0, ignorados = 0, preservadosCuradoria = 0;
        foreach (var item in itens)
        {
            var definicao = CategoriasPoi.Buscar(TextoDoItem(item, "categoria"));
            var nome = TextoDoItem(item, "nome")?.Trim();
            var latitude = NumeroDoItem(item, "latitude", "lat");
            var longitude = NumeroDoItem(item, "longitude", "lon");
            var osmTipo = TextoDoItem(item, "osmTipo")?.Trim().ToLowerInvariant();
            var osmId = NumeroDoItem(item, "osmId");
            if (definicao is null || string.IsNullOrWhiteSpace(nome)
                || latitude is null || longitude is null
                || osmTipo is not ("node" or "way" or "relation")
                || osmId is null or <= 0)
            {
                ignorados++;
                continue;
            }
            var chave = (osmTipo, (long)osmId.Value);
            vistos.Add(chave);
            if (!porOsm.TryGetValue(chave, out var poi))
            {
                poi = new Poi
                {
                    Id = Guid.NewGuid(),
                    Origem = OrigensPoi.Osm,
                    OsmTipo = osmTipo,
                    OsmId = (long)osmId.Value,
                    StatusCuradoria = StatusCuradoriaPoi.Ativo,
                    CreatedAt = agora.UtcDateTime
                };
                db.Pois.Add(poi);
                porOsm[chave] = poi;
                criados++;
            }
            else atualizados++;
            poi.OsmNome = Cortar(nome, 240);
            poi.OsmCategoria = definicao.Categoria;
            poi.UltimaVezVistoOsmEmUtc = agora;
            if (poi.StatusCuradoria == StatusCuradoriaPoi.SumidoOsm)
                poi.StatusCuradoria = StatusCuradoriaPoi.Ativo;
            // Curadoria vence importacao: POI editado a mao ou manual
            // mantem nome, categoria, prioridade e posicao da tela.
            if (poi.EditadoManualmente || poi.Origem == OrigensPoi.Manual)
            {
                preservadosCuradoria++;
                continue;
            }
            poi.Nome = Cortar(nome, 240);
            poi.Categoria = definicao.Categoria;
            poi.Prioridade = definicao.Prioridade;
            poi.Localizacao = Ponto(longitude.Value, latitude.Value);
            poi.UpdatedAt = agora.UtcDateTime;
        }

        var sumidos = 0;
        if (loteCompleto)
        {
            foreach (var poi in existentes.Where(x =>
                x.Origem == OrigensPoi.Osm
                && !vistos.Contains((x.OsmTipo!, x.OsmId!.Value))
                && x.StatusCuradoria == StatusCuradoriaPoi.Ativo))
            {
                poi.StatusCuradoria = StatusCuradoriaPoi.SumidoOsm;
                poi.UpdatedAt = agora.UtcDateTime;
                sumidos++;
            }
        }

        await db.SaveChangesAsync(ct);
        var ligacoes = await RecalcularLigacoesPoiParadaAsync(ct);
        return new
        {
            tipo = TiposImportacaoLoteAdmin.Pois,
            totalItens = itens.Count,
            criados,
            atualizados,
            ignorados,
            preservadosCuradoria,
            sumidosOsm = sumidos,
            loteCompleto,
            ligacoesParada = ligacoes
        };
    }

    // Ligacao POI -> paradas proximas pelo raio da categoria, em
    // PostGIS. Recalcula a tabela inteira no lote e versao nova de
    // padrao nao exige religar, porque a leitura casa pela
    // ocorrencia da parada na versao pedida.
    //
    // O cast ::geography nos dois lados do join derrotava os
    // indices GiST de geometry de Pois.Localizacao e
    // Paradas.Localizacao: cada POI era comparado com todas as
    // paradas em distancia esferoide e o aplicar do lote estourava
    // o timeout do proxy. Agora um pre-filtro em geometry (graus)
    // usa o GiST das paradas para achar as candidatas de cada POI
    // e so nelas roda a confirmacao exata em geography, com o
    // mesmo ST_DWithin de antes: o resultado nao muda.
    //
    // Margem do pre-filtro: 1 grau de longitude vale
    // 111320*cos(latitude) metros, cerca de 102500 m no Rio
    // (latitude -22,9), e 1 grau de latitude vale cerca de
    // 110600 m. Dividir o raio por 90000 gera um raio em graus
    // maior que o necessario nos dois eixos, com folga de sobra
    // para latitude ate uns 35 graus: nenhuma parada dentro do
    // raio em metros fica fora do pre-filtro.
    internal const double MetrosPorGrauPreFiltroPoi = 90_000;

    internal static string SqlRecalculoLigacoesPoiParada()
    {
        var raios = string.Join("\n", CategoriasPoi.Todas.Select(x =>
            $"WHEN '{x.Categoria}' THEN {x.RaioMetros.ToString(CultureInfo.InvariantCulture)}"));
        var metrosPorGrau = MetrosPorGrauPreFiltroPoi
            .ToString(CultureInfo.InvariantCulture);
        // SQL montado so com as constantes de categoria/raio acima,
        // sem nenhum valor vindo do lote ou da requisicao.
        return $"""
            DELETE FROM "PoiParadas";
            INSERT INTO "PoiParadas"
                ("Id", "PoiId", "ParadaId", "DistanciaMetros", "DistanciaAPeMetros",
                 "CreatedAt", "UpdatedAt", "Ativo")
            SELECT gen_random_uuid(), p."Id", s."Id",
                   ST_Distance(p."Localizacao"::geography, s."Localizacao"::geography),
                   NULL, now(), now(), true
            FROM (
                SELECT "Id", "Localizacao",
                       CASE "Categoria" {raios} ELSE 300 END AS "RaioMetros"
                FROM "Pois"
                WHERE "StatusCuradoria" <> 'OCULTO' AND "Ativo"
            ) p
            JOIN LATERAL (
                SELECT s."Id", s."Localizacao"
                FROM "Paradas" s
                WHERE s."Ativo"
                  AND s."Localizacao" && ST_Expand(
                        p."Localizacao", p."RaioMetros" / {metrosPorGrau}.0)
                  AND ST_DWithin(p."Localizacao", s."Localizacao",
                        p."RaioMetros" / {metrosPorGrau}.0)
                  AND ST_DWithin(p."Localizacao"::geography,
                        s."Localizacao"::geography, p."RaioMetros")
            ) s ON true;
            """;
    }

    private async Task<int> RecalcularLigacoesPoiParadaAsync(CancellationToken ct)
    {
#pragma warning disable EF1002
        await db.Database.ExecuteSqlRawAsync(
            SqlRecalculoLigacoesPoiParada(), ct);
#pragma warning restore EF1002
        return await db.PoiParadas.CountAsync(ct);
    }

    // ---------- Leitura de campos do payload ----------

    private static Point Ponto(double longitude, double latitude) =>
        new(Arredondar(longitude), Arredondar(latitude)) { SRID = 4326 };

    private static string Cortar(string texto, int maximo) =>
        texto.Length <= maximo ? texto : texto[..maximo];

    private static string? CortarOuNulo(string? texto, int maximo) =>
        string.IsNullOrWhiteSpace(texto) ? null : Cortar(texto.Trim(), maximo);

    internal static string? TextoDoItem(JsonElement item, params string[] campos)
    {
        foreach (var campo in campos)
            if (item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty(campo, out var valor)
                && valor.ValueKind == JsonValueKind.String)
                return valor.GetString();
        return null;
    }

    internal static double? NumeroDoItem(JsonElement item, params string[] campos)
    {
        foreach (var campo in campos)
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty(campo, out var valor))
                continue;
            if (valor.ValueKind == JsonValueKind.Number && valor.TryGetDouble(out var numero))
                return numero;
            if (valor.ValueKind == JsonValueKind.String
                && double.TryParse(valor.GetString(), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var texto))
                return texto;
        }
        return null;
    }

    internal static Guid? GuidDoItem(JsonElement item, params string[] campos)
    {
        var texto = TextoDoItem(item, campos);
        return Guid.TryParse(texto, out var id) && id != Guid.Empty ? id : null;
    }

    internal static bool? BooleanoDoItem(JsonElement item, params string[] campos)
    {
        foreach (var campo in campos)
            if (item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty(campo, out var valor)
                && valor.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return valor.GetBoolean();
        return null;
    }

    // Data do lote pode vir com offset local (varredura offline em
    // -03:00); o Postgres so aceita DateTimeOffset em UTC nas colunas
    // timestamp with time zone, entao normaliza na leitura.
    internal static DateTimeOffset? DataDoItem(JsonElement item, params string[] campos)
    {
        var texto = TextoDoItem(item, campos);
        return DateTimeOffset.TryParse(texto, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var data)
            ? data.ToUniversalTime() : null;
    }

    // Geometria GeoJSON opcional do lote: LineString de pares
    // [longitude, latitude]. Forma errada vira nula, nao derruba o lote.
    internal static LineString? LinhaDoItem(JsonElement item, string campo)
    {
        if (!item.TryGetProperty(campo, out var geometria)
            || geometria.ValueKind != JsonValueKind.Object
            || TextoDoItem(geometria, "type") != "LineString"
            || !geometria.TryGetProperty("coordinates", out var coordenadas)
            || coordenadas.ValueKind != JsonValueKind.Array)
            return null;
        var pontos = new List<Coordinate>();
        foreach (var par in coordenadas.EnumerateArray())
        {
            if (par.ValueKind != JsonValueKind.Array || par.GetArrayLength() < 2
                || !par[0].TryGetDouble(out var longitude)
                || !par[1].TryGetDouble(out var latitude))
                return null;
            pontos.Add(new Coordinate(Arredondar(longitude), Arredondar(latitude)));
        }
        return pontos.Count >= 2
            ? new LineString(pontos.ToArray()) { SRID = 4326 } : null;
    }
}
