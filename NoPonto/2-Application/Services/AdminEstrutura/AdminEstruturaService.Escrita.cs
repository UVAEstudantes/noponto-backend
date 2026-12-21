using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using NoPonto.Application.DTOs.EstruturaAdmin;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.AdminEstrutura;

public sealed partial class AdminEstruturaService
{
    private const double DistanciaGrandeMetros = 2000;
    private const double LateralAvisoMetros = 50;
    private const double LateralBloqueioMetros = 300;

    // Mover o pino e seguro no lugar: nao muda fracao, matching nem
    // historico. Sobrevive a reimportacao de onibus/BRT; a de trem
    // sobrescreve a posicao, entao correcao em estacao de trem pode
    // precisar ser refeita depois de importar.
    public async Task<MoverParadaAdminResposta> MoverParadaAsync(
        Guid paradaId, MoverParadaAdminRequest body, string? ator,
        CancellationToken ct = default)
    {
        ValidarCoordenadas(body.Latitude, body.Longitude);
        var justificativa = ValidarJustificativa(body.Justificativa);
        var latitude = Arredondar(body.Latitude!.Value);
        var longitude = Arredondar(body.Longitude!.Value);

        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        var parada = await db.Paradas
            .FromSqlInterpolated($"SELECT * FROM \"Paradas\" WHERE \"Id\" = {paradaId} FOR UPDATE")
            .SingleOrDefaultAsync(ct)
            ?? throw Erro(404, "Parada não encontrada.", "parada_nao_encontrada");
        var latAnterior = parada.Localizacao.Y;
        var lonAnterior = parada.Localizacao.X;
        var distancia = DistanciaMetros(latAnterior, lonAnterior, latitude, longitude);
        if (distancia > DistanciaGrandeMetros && !body.ConfirmarDistanciaGrande)
            throw Erro(400,
                $"Movimento de {distancia:0} m passa de {DistanciaGrandeMetros:0} m; " +
                "confirme com confirmarDistanciaGrande=true para prosseguir.",
                "distancia_grande");

        parada.Localizacao = new Point(longitude, latitude) { SRID = 4326 };
        parada.UpdatedAt = DateTime.UtcNow;
        db.AuditoriaAdminEstrutura.Add(new AuditoriaAdminEstrutura
        {
            Id = Guid.NewGuid(),
            CriadoEmUtc = DateTimeOffset.UtcNow,
            Ator = ValidarAtor(ator),
            Acao = AcoesAuditoriaAdminEstrutura.ParadaLocalizacaoMovida,
            EntidadeTipo = "PARADA",
            EntidadeId = paradaId,
            ParadaId = paradaId,
            Antes = JsonSerializer.Serialize(new
            {
                latitude = Arredondar(latAnterior), longitude = Arredondar(lonAnterior)
            }),
            Depois = JsonSerializer.Serialize(new
            {
                latitude, longitude, distanciaMovidaMetros = Math.Round(distancia, 1)
            }),
            Justificativa = justificativa
        });
        await db.SaveChangesAsync(ct);
        var impacto = await ImpactoParadaAsync(paradaId, ct);
        await transacao.CommitAsync(ct);
        return new MoverParadaAdminResposta(
            parada.Id, parada.Codigo, parada.Nome,
            Arredondar(latAnterior), Arredondar(lonAnterior),
            latitude, longitude, Math.Round(distancia, 1), impacto);
    }

    private sealed class ProjecaoLinha
    {
        public bool Valida { get; set; }
        public double ComprimentoMetros { get; set; }
    }

    private sealed class ProjecaoOcorrenciaLinha
    {
        public Guid ParadaId { get; set; }
        public double PosicaoTracado { get; set; }
        public double DistanciaAcumuladaMetros { get; set; }
        public double DistanciaDaLinhaMetros { get; set; }
    }

    // Valida a geometria recebida e devolve as coordenadas. Pura, sem
    // banco, para os testes cobrirem as recusas.
    internal static Coordinate[] ValidarGeometria(GeometriaGeoJsonAdmin geometria)
    {
        if (!string.Equals(geometria.Type, "LineString", StringComparison.OrdinalIgnoreCase))
            throw Erro(400, "geometria.type deve ser LineString.", "geometria_invalida");
        if (geometria.Coordinates is null || geometria.Coordinates.Count < 2)
            throw Erro(400, "geometria precisa de pelo menos 2 pontos.", "geometria_invalida");
        var coordenadas = new Coordinate[geometria.Coordinates.Count];
        for (var i = 0; i < coordenadas.Length; i++)
        {
            var par = geometria.Coordinates[i];
            if (par is null || par.Length < 2)
                throw Erro(400, $"geometria.coordinates[{i}] deve ser [longitude, latitude].",
                    "geometria_invalida");
            ValidarCoordenadas(par[1], par[0]);
            coordenadas[i] = new Coordinate(Arredondar(par[0]), Arredondar(par[1]));
            if (i > 0 && coordenadas[i].Equals2D(coordenadas[i - 1]))
                throw Erro(400,
                    $"geometria tem pontos consecutivos duplicados na posicao {i}.",
                    "geometria_invalida");
        }
        return coordenadas;
    }

    internal static void ValidarOcorrencias(IReadOnlyList<Guid> paradaIds)
    {
        if (paradaIds.Count < 2)
            throw Erro(400, "ocorrenciasParadaIds precisa de pelo menos 2 paradas.",
                "ocorrencias_invalidas");
        for (var i = 1; i < paradaIds.Count; i++)
            if (paradaIds[i] == paradaIds[i - 1])
                throw Erro(400,
                    $"ocorrenciasParadaIds tem parada consecutiva duplicada na posicao {i}.",
                    "ocorrencias_invalidas");
        if (paradaIds.Any(x => x == Guid.Empty))
            throw Erro(400, "ocorrenciasParadaIds contem id vazio.", "ocorrencias_invalidas");
    }

    // Monotonicidade da projecao e distancia lateral de cada ocorrencia
    // ja projetada no PostGIS. Lateral acima de 50 m vira aviso; acima
    // de 300 m bloqueia, porque a parada nao pertence a esse traçado.
    internal static IReadOnlyList<string> ValidarProjecoes(
        IReadOnlyList<(Guid ParadaId, string Codigo, double Posicao, double Lateral)> projecoes)
    {
        var avisos = new List<string>();
        for (var i = 0; i < projecoes.Count; i++)
        {
            var atual = projecoes[i];
            if (i > 0 && atual.Posicao < projecoes[i - 1].Posicao - 1e-9)
                throw Erro(400,
                    $"Parada {atual.Codigo} (ordem {i + 1}) projeta antes da anterior " +
                    $"no traçado ({atual.Posicao:0.######} < {projecoes[i - 1].Posicao:0.######}); " +
                    "reordene as ocorrencias ou ajuste a geometria.",
                    "projecao_nao_monotonica");
            if (atual.Lateral > LateralBloqueioMetros)
                throw Erro(400,
                    $"Parada {atual.Codigo} (ordem {i + 1}) fica a {atual.Lateral:0} m do " +
                    $"traçado, acima do limite de {LateralBloqueioMetros:0} m.",
                    "parada_longe_do_tracado");
            if (atual.Lateral > LateralAvisoMetros)
                avisos.Add(
                    $"Parada {atual.Codigo} (ordem {i + 1}) fica a {atual.Lateral:0} m do traçado.");
        }
        return avisos;
    }

    public async Task<NovaVersaoPadraoAdminResposta> CriarVersaoAsync(
        Guid padraoOperacionalId, NovaVersaoPadraoAdminRequest body, string? ator,
        CancellationToken ct = default)
    {
        var justificativa = ValidarJustificativa(body.Justificativa);
        var topologiaPedida = body.Topologia?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(topologiaPedida)
            && topologiaPedida is not (TopologiasPadrao.Linear or TopologiasPadrao.Circular))
            throw Erro(400, "topologia deve ser LINEAR ou CIRCULAR.", "topologia_invalida");
        if (body.OcorrenciasParadaIds is not null)
            ValidarOcorrencias(body.OcorrenciasParadaIds);
        var coordenadasPedidas = body.Geometria is null
            ? null : ValidarGeometria(body.Geometria);
        await ExpirarTestesVencidosAsync(_clock.GetUtcNow(),
            padraoOperacionalId: padraoOperacionalId, ct: ct);

        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        var (padrao, linhaId) = await TravarPadraoAsync(padraoOperacionalId, ct);
        // Publicar por cima de um teste vigente atropelaria a volta
        // automatica; rascunho continua permitido.
        if (body.Publicar && padrao.TesteVersaoId.HasValue)
            throw Erro(409,
                "Ha uma ativacao em teste vigente neste padrao; confirme, " +
                "recuse ou espere expirar antes de publicar.",
                "teste_em_andamento");
        if (padrao.VersaoAtualId != body.VersaoBaseId)
            throw Erro(409,
                "A versão atual do padrão mudou desde a leitura; recarregue e tente de novo.",
                "versao_desatualizada");

        PadraoVersao? baseVersao = null;
        IReadOnlyList<Guid> ocorrenciasBase = [];
        if (body.VersaoBaseId.HasValue)
        {
            baseVersao = await db.PadroesVersoes
                .SingleOrDefaultAsync(x => x.Id == body.VersaoBaseId.Value
                    && x.PadraoOperacionalId == padraoOperacionalId, ct)
                ?? throw Erro(404, "Versão base não encontrada neste padrão.",
                    "versao_base_nao_encontrada");
            ocorrenciasBase = await db.OcorrenciasParadasPadroes.AsNoTracking()
                .Where(x => x.PadraoVersaoId == baseVersao.Id)
                .OrderBy(x => x.Ordem).Select(x => x.ParadaId).ToListAsync(ct);
        }
        var coordenadas = coordenadasPedidas
            ?? baseVersao?.Geometria.Coordinates
            ?? throw Erro(400,
                "Sem versão base, geometria é obrigatória.", "geometria_obrigatoria");
        var paradaIds = body.OcorrenciasParadaIds ?? ocorrenciasBase;
        if (paradaIds.Count == 0)
            throw Erro(400,
                "Sem versão base, ocorrenciasParadaIds é obrigatório.",
                "ocorrencias_obrigatorias");
        ValidarOcorrencias(paradaIds);
        var topologia = topologiaPedida ?? baseVersao?.Topologia ?? TopologiasPadrao.Linear;

        var paradas = await db.Paradas.AsNoTracking()
            .Where(x => paradaIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Codigo, x.ChaveCanonica })
            .ToDictionaryAsync(x => x.Id, ct);
        var faltando = paradaIds.FirstOrDefault(x => !paradas.ContainsKey(x));
        if (faltando != Guid.Empty)
            throw Erro(404, $"Parada {faltando} não encontrada.", "parada_nao_encontrada");

        var geometria = new LineString(coordenadas) { SRID = 4326 };
        var wkt = geometria.AsText();
        var projecao = (await db.Database.SqlQueryRaw<ProjecaoLinha>("""
            SELECT ST_IsValid(ST_GeomFromText({0}, 4326)) AS "Valida",
                   ST_Length(ST_GeomFromText({0}, 4326)::geography) AS "ComprimentoMetros"
            """, wkt).ToListAsync(ct)).Single();
        if (!projecao.Valida)
            throw Erro(400, "geometria inválida segundo o PostGIS (ST_IsValid).",
                "geometria_invalida");
        if (projecao.ComprimentoMetros <= 0)
            throw Erro(400, "geometria com comprimento zero.", "geometria_invalida");

        var idsArray = paradaIds.ToArray();
        var projetadas = await db.Database.SqlQueryRaw<ProjecaoOcorrenciaLinha>("""
            SELECT p."Id" AS "ParadaId",
                   ST_LineLocatePoint(ST_GeomFromText({0}, 4326), p."Localizacao")
                       AS "PosicaoTracado",
                   ST_Length(ST_LineSubstring(ST_GeomFromText({0}, 4326), 0,
                       ST_LineLocatePoint(ST_GeomFromText({0}, 4326), p."Localizacao"))
                       ::geography) AS "DistanciaAcumuladaMetros",
                   ST_Distance(p."Localizacao"::geography,
                       ST_GeomFromText({0}, 4326)::geography) AS "DistanciaDaLinhaMetros"
            FROM unnest({1}::uuid[]) WITH ORDINALITY AS entrada("ParadaId", "Ordem")
            JOIN "Paradas" p ON p."Id" = entrada."ParadaId"
            ORDER BY entrada."Ordem"
            """, wkt, idsArray).ToListAsync(ct);
        if (projetadas.Count != paradaIds.Count)
            throw Erro(404, "Alguma parada das ocorrências não foi encontrada.",
                "parada_nao_encontrada");
        var avisos = ValidarProjecoes(projetadas.Select((x, i) => (
            x.ParadaId, paradas[x.ParadaId].Codigo, x.PosicaoTracado,
            x.DistanciaDaLinhaMetros)).ToArray()).ToList();

        var hash = HashCanonico(topologia, coordenadas, projetadas.Select((x, i) => (
            i + 1,
            paradas[x.ParadaId].ChaveCanonica ?? x.ParadaId.ToString("N"),
            x.PosicaoTracado, x.DistanciaAcumuladaMetros,
            x.DistanciaDaLinhaMetros)).ToArray());
        var diff = CalcularDiff(ocorrenciasBase, paradaIds);
        var agora = DateTimeOffset.UtcNow;

        var existente = await db.PadroesVersoes.SingleOrDefaultAsync(x =>
            x.PadraoOperacionalId == padraoOperacionalId && x.HashEstrutural == hash, ct);
        if (existente is not null)
        {
            if (existente.ResultadoValidacao == ResultadosValidacaoPadrao.Rejeitada)
                throw Erro(409,
                    "Já existe versão rejeitada com esse conteúdo; ajuste geometria ou ocorrências.",
                    "versao_rejeitada_existente");
            if (body.Publicar)
                await PublicarInternoAsync(padrao, linhaId, existente, body.VersaoBaseId,
                    ocorrenciasBase, paradaIds, justificativa, ator,
                    AcoesAuditoriaAdminEstrutura.VersaoReutilizadaPublicada, ct);
            else
                RegistrarAuditoriaVersao(padrao, linhaId, existente, body.VersaoBaseId,
                    AcoesAuditoriaAdminEstrutura.VersaoCriada, justificativa, ator,
                    new { reutilizada = true, publicada = false });
            await db.SaveChangesAsync(ct);
            await transacao.CommitAsync(ct);
            return new NovaVersaoPadraoAdminResposta(
                padraoOperacionalId, existente.Id, existente.Numero, true,
                body.Publicar, existente.ResultadoValidacao, hash,
                existente.ComprimentoMetros, paradaIds.Count, diff, avisos);
        }

        var numero = (await db.PadroesVersoes
            .Where(x => x.PadraoOperacionalId == padraoOperacionalId)
            .MaxAsync(x => (int?)x.Numero, ct) ?? 0) + 1;
        var versao = new PadraoVersao
        {
            Id = Guid.NewGuid(),
            PadraoOperacionalId = padraoOperacionalId,
            Numero = numero,
            Geometria = geometria,
            Topologia = topologia,
            ComprimentoMetros = projecao.ComprimentoMetros,
            HashEstrutural = hash,
            MetodoConstrucao = "MANUAL_ADMIN",
            Confianca = 1,
            AlgoritmoVersao = "admin-estrutura-1",
            ResultadoValidacao = body.Publicar
                ? ResultadosValidacaoPadrao.Valida : ResultadosValidacaoPadrao.Pendente,
            Relatorio = JsonSerializer.Serialize(new
            {
                origem = "painel-admin",
                versaoBaseId = body.VersaoBaseId,
                avisos
            }),
            CriadoEmUtc = agora,
            PublicadoEmUtc = body.Publicar ? agora : null
        };
        db.PadroesVersoes.Add(versao);
        for (var i = 0; i < projetadas.Count; i++)
            db.OcorrenciasParadasPadroes.Add(new OcorrenciaParadaPadrao
            {
                Id = Guid.NewGuid(),
                PadraoVersaoId = versao.Id,
                ParadaId = projetadas[i].ParadaId,
                Ordem = i + 1,
                PosicaoTracado = projetadas[i].PosicaoTracado,
                DistanciaAcumuladaMetros = projetadas[i].DistanciaAcumuladaMetros,
                DistanciaDaLinhaMetros = projetadas[i].DistanciaDaLinhaMetros
            });
        // Grava a versao antes da troca: a FK de VersaoAtualId exige a
        // linha da versao existente na mesma transacao.
        await db.SaveChangesAsync(ct);
        if (body.Publicar)
        {
            // CAS de novo na troca: a trava da linha do padrao ja segura
            // a concorrencia, mas o UPDATE condicionado e a garantia.
            var afetados = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "PadroesOperacionais" SET "VersaoAtualId" = {versao.Id}
                WHERE "Id" = {padraoOperacionalId}
                  AND "VersaoAtualId" IS NOT DISTINCT FROM {body.VersaoBaseId}
                """, ct);
            if (afetados != 1)
                throw Erro(409,
                    "A versão atual do padrão mudou desde a leitura; recarregue e tente de novo.",
                    "versao_desatualizada");
            await GravarOverridesAsync(padraoOperacionalId, ocorrenciasBase, paradaIds,
                justificativa, ator, ct);
        }
        RegistrarAuditoriaVersao(padrao, linhaId, versao, body.VersaoBaseId,
            body.Publicar
                ? AcoesAuditoriaAdminEstrutura.VersaoCriadaPublicada
                : AcoesAuditoriaAdminEstrutura.VersaoCriada,
            justificativa, ator,
            new { reutilizada = false, publicada = body.Publicar, avisos });
        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);
        return new NovaVersaoPadraoAdminResposta(
            padraoOperacionalId, versao.Id, numero, false, body.Publicar,
            versao.ResultadoValidacao, hash, versao.ComprimentoMetros,
            paradaIds.Count, diff, avisos);
    }

    // Publica uma versao existente do padrao (rascunho ou rollback)
    // com CAS sobre a versao atual esperada.
    public async Task<PublicarVersaoPadraoAdminResposta> PublicarVersaoAsync(
        Guid padraoOperacionalId, Guid versaoId, PublicarVersaoPadraoAdminRequest body,
        string? ator, CancellationToken ct = default)
    {
        var justificativa = ValidarJustificativa(body.Justificativa);
        await ExpirarTestesVencidosAsync(_clock.GetUtcNow(),
            padraoOperacionalId: padraoOperacionalId, ct: ct);
        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        var (padrao, linhaId) = await TravarPadraoAsync(padraoOperacionalId, ct);
        // Publicar por cima de um teste vigente atropelaria a volta
        // automatica para a versao anterior guardada.
        if (padrao.TesteVersaoId.HasValue)
            throw Erro(409,
                "Ha uma ativacao em teste vigente neste padrao; confirme, " +
                "recuse ou espere expirar antes de publicar.",
                "teste_em_andamento");
        if (padrao.VersaoAtualId != body.VersaoEsperadaId)
            throw Erro(409,
                "A versão atual do padrão mudou desde a leitura; recarregue e tente de novo.",
                "versao_desatualizada");
        var versao = await db.PadroesVersoes.SingleOrDefaultAsync(x =>
            x.Id == versaoId && x.PadraoOperacionalId == padraoOperacionalId, ct)
            ?? throw Erro(404, "Versão não encontrada neste padrão.", "versao_nao_encontrada");
        if (versao.ResultadoValidacao == ResultadosValidacaoPadrao.Rejeitada)
            throw Erro(409, "Versão rejeitada não pode ser publicada.", "versao_rejeitada");

        var anterior = body.VersaoEsperadaId.HasValue
            ? await db.OcorrenciasParadasPadroes.AsNoTracking()
                .Where(x => x.PadraoVersaoId == body.VersaoEsperadaId.Value)
                .OrderBy(x => x.Ordem).Select(x => x.ParadaId).ToListAsync(ct)
            : [];
        var nova = await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => x.PadraoVersaoId == versaoId)
            .OrderBy(x => x.Ordem).Select(x => x.ParadaId).ToListAsync(ct);
        await PublicarInternoAsync(padrao, linhaId, versao, body.VersaoEsperadaId,
            anterior, nova, justificativa, ator,
            AcoesAuditoriaAdminEstrutura.VersaoPublicada, ct);
        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);
        return new PublicarVersaoPadraoAdminResposta(
            padraoOperacionalId, versao.Id, versao.Numero, body.VersaoEsperadaId,
            CalcularDiff(anterior, nova), []);
    }

    private async Task<(PadraoOperacional Padrao, Guid LinhaId)> TravarPadraoAsync(
        Guid padraoOperacionalId, CancellationToken ct)
    {
        var padrao = await db.PadroesOperacionais
            .FromSqlInterpolated(
                $"SELECT * FROM \"PadroesOperacionais\" WHERE \"Id\" = {padraoOperacionalId} FOR UPDATE")
            .SingleOrDefaultAsync(ct)
            ?? throw Erro(404, "Padrão operacional não encontrado.", "padrao_nao_encontrado");
        // Entidade ja rastreada neste contexto voltaria com os valores
        // antigos; recarregar depois da trava garante que o CAS le o
        // estado gravado, nao o da leitura anterior.
        await db.Entry(padrao).ReloadAsync(ct);
        var linhaId = await db.Sentidos.AsNoTracking()
            .Where(x => x.Id == padrao.SentidoId).Select(x => x.LinhaId)
            .SingleAsync(ct);
        return (padrao, linhaId);
    }

    // Troca VersaoAtualId com CAS, marca a versao como valida/publicada
    // (rascunho PENDENTE vira VALIDA ao publicar) e grava diff de
    // ocorrencias como overrides, obsoletando os anteriores.
    private async Task PublicarInternoAsync(
        PadraoOperacional padrao, Guid linhaId, PadraoVersao versao, Guid? versaoEsperadaId,
        IReadOnlyList<Guid> ocorrenciasAnteriores, IReadOnlyList<Guid> ocorrenciasNovas,
        string justificativa, string? ator, string acaoAuditoria, CancellationToken ct)
    {
        // Marca a versao valida/publicada e grava ANTES de ela virar a
        // atual: o trigger TR_PadroesVersoes_Imutavel bloqueia UPDATE
        // em versao que ja e a atual do padrao (so aceita carimbar
        // PublicadoEmUtc), entao trocar VersaoAtualId primeiro e
        // depois mudar ResultadoValidacao de PENDENTE para VALIDA
        // estoura a trigger e derruba a transacao inteira.
        if (versao.ResultadoValidacao == ResultadosValidacaoPadrao.Pendente)
            versao.ResultadoValidacao = ResultadosValidacaoPadrao.Valida;
        versao.PublicadoEmUtc ??= DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        var afetados = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "PadroesOperacionais" SET "VersaoAtualId" = {versao.Id}
            WHERE "Id" = {padrao.Id}
              AND "VersaoAtualId" IS NOT DISTINCT FROM {versaoEsperadaId}
            """, ct);
        if (afetados != 1)
            throw Erro(409,
                "A versão atual do padrão mudou desde a leitura; recarregue e tente de novo.",
                "versao_desatualizada");
        await GravarOverridesAsync(padrao.Id, ocorrenciasAnteriores, ocorrenciasNovas,
            justificativa, ator, ct);
        RegistrarAuditoriaVersao(padrao, linhaId, versao, versaoEsperadaId, acaoAuditoria,
            justificativa, ator, new { publicada = true });
    }

    // O override registra a intencao manual sobre as ocorrencias para
    // uma reaplicacao futura na importacao; hoje ninguem consome, entao
    // reimportar pode sobrescrever a versao manual publicada.
    private async Task GravarOverridesAsync(
        Guid padraoOperacionalId, IReadOnlyList<Guid> anterior, IReadOnlyList<Guid> nova,
        string justificativa, string? ator, CancellationToken ct)
    {
        var agora = DateTimeOffset.UtcNow;
        var ativos = await db.OverridesOcorrenciasPadroes
            .Where(x => x.PadraoOperacionalId == padraoOperacionalId && x.ObsoletoEmUtc == null)
            .ToListAsync(ct);
        foreach (var antigo in ativos)
        {
            antigo.ObsoletoEmUtc = agora;
            antigo.Ativo = false;
            antigo.UpdatedAt = DateTime.UtcNow;
        }
        void Adicionar(Guid paradaId, string acao, int? ordem) =>
            db.OverridesOcorrenciasPadroes.Add(new OverrideOcorrenciaPadrao
            {
                Id = Guid.NewGuid(),
                PadraoOperacionalId = padraoOperacionalId,
                ParadaId = paradaId,
                Acao = acao,
                OrdemDesejada = ordem,
                Justificativa = justificativa,
                CriadoPor = ValidarAtor(ator),
                Ativo = true
            });
        // Mesmo casamento do diff, agora com a ordem exata de cada
        // ocorrencia, inclusive parada repetida em circular.
        var posicoesAnteriores = anterior
            .Select((id, indice) => (id, ordem: indice + 1))
            .GroupBy(x => x.id)
            .ToDictionary(g => g.Key, g => new Queue<int>(g.Select(x => x.ordem)));
        var casadas = new HashSet<int>();
        for (var i = 0; i < nova.Count; i++)
        {
            if (posicoesAnteriores.TryGetValue(nova[i], out var fila) && fila.Count > 0)
            {
                var ordemAnterior = fila.Dequeue();
                casadas.Add(ordemAnterior);
                if (ordemAnterior != i + 1)
                    Adicionar(nova[i], AcoesOverrideOcorrencia.Mover, i + 1);
            }
            else Adicionar(nova[i], AcoesOverrideOcorrencia.Incluir, i + 1);
        }
        for (var i = 0; i < anterior.Count; i++)
            if (!casadas.Contains(i + 1))
                Adicionar(anterior[i], AcoesOverrideOcorrencia.Excluir, null);
    }

    private void RegistrarAuditoriaVersao(
        PadraoOperacional padrao, Guid linhaId, PadraoVersao versao, Guid? versaoAnteriorId,
        string acao, string justificativa, string? ator, object depois)
    {
        db.AuditoriaAdminEstrutura.Add(new AuditoriaAdminEstrutura
        {
            Id = Guid.NewGuid(),
            CriadoEmUtc = DateTimeOffset.UtcNow,
            Ator = ValidarAtor(ator),
            Acao = acao,
            EntidadeTipo = "PADRAO_VERSAO",
            EntidadeId = versao.Id,
            LinhaId = linhaId,
            PadraoOperacionalId = padrao.Id,
            PadraoVersaoAnteriorId = versaoAnteriorId,
            PadraoVersaoNovaId = versao.Id,
            Antes = versaoAnteriorId is null ? null
                : JsonSerializer.Serialize(new { versaoAtualId = versaoAnteriorId }),
            Depois = JsonSerializer.Serialize(new
            {
                versaoId = versao.Id,
                numero = versao.Numero,
                hashEstrutural = versao.HashEstrutural,
                detalhe = depois
            }),
            Justificativa = justificativa
        });
    }
}
