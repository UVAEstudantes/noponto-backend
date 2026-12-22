using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using NoPonto.Application.DTOs.Compartilhado;
using NoPonto.Application.DTOs.EstruturaAdmin;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.AdminEstrutura;

// Leitura e decisao da auditoria de tracado fora da rua. O problema
// pertence a versao auditada: a lista padrao mostra so versao atual
// (problema de versao trocada nao incomoda mais) e aceitar grava
// auditoria append-only junto da mudanca de status.
public sealed partial class AdminEstruturaService
{
    public async Task<ResumoAuditoriaTracadoAdminResposta> ResumoAuditoriaTracadoAsync(
        CancellationToken ct = default)
    {
        var atuais = db.AuditoriaTracadoProblemas.AsNoTracking()
            .Where(x => x.PadraoVersao.PadraoOperacional.VersaoAtualId == x.PadraoVersaoId);
        var abertos = atuais.Where(x => x.Status == StatusProblemaTracado.Aberto);
        var ultima = await db.AuditoriaTracadoExecucoes.AsNoTracking()
            .OrderByDescending(x => x.ImportadoEmUtc).ThenByDescending(x => x.Id)
            .Select(x => new { x.Id, x.GeradoEmUtc, x.ImportadoEmUtc, x.Fonte })
            .FirstOrDefaultAsync(ct);
        return new ResumoAuditoriaTracadoAdminResposta(
            await atuais.CountAsync(ct),
            await abertos.CountAsync(ct),
            await atuais.CountAsync(x => x.Status == StatusProblemaTracado.Aceito, ct),
            await abertos.CountAsync(x => x.Gravidade == GravidadesProblemaTracado.Forte, ct),
            await abertos.CountAsync(x => x.Gravidade == GravidadesProblemaTracado.Medio, ct),
            await abertos.CountAsync(x => x.Gravidade == GravidadesProblemaTracado.Detalhe, ct),
            await abertos
                .Select(x => x.PadraoVersao.PadraoOperacional.Sentido.LinhaId)
                .Distinct().CountAsync(ct),
            await abertos.CountAsync(x => x.ProvavelViaInterna, ct),
            await abertos.Select(x => x.LocalChave).Distinct().CountAsync(ct),
            await abertos.CountAsync(x =>
                x.Classe == ClassesProblemaTracado.ForaDaRua && !x.JaForaDoDetalhe, ct),
            await abertos.CountAsync(x =>
                x.Classe == ClassesProblemaTracado.CorteProvavel, ct),
            await abertos.CountAsync(x =>
                x.Classe == ClassesProblemaTracado.SemConexaoNaMalha, ct),
            await abertos.CountAsync(x => x.JaForaDoDetalhe, ct),
            Math.Round(await abertos.SumAsync(x => (double?)x.ExtensaoMetros, ct) ?? 0, 1),
            ultima?.Id, ultima?.GeradoEmUtc, ultima?.ImportadoEmUtc, ultima?.Fonte);
    }

    // Ordenacao permitida: gravidade, score, extensao, distanciaMaxima,
    // razao, excesso, linha, atualizadoEmUtc. Padrao "-gravidade,-score".
    // Ja-fora-do-detalhe fica escondido por padrao (duplica a lista
    // principal); incluirJaForaDoDetalhe=true mostra.
    public async Task<PaginacaoRespostaDTO<ProblemaTracadoAdminResposta>>
        ListarProblemasTracadoAsync(
            string? busca, string? gravidade, string? status, Guid? linhaId,
            Guid? padraoVersaoId, bool? provavelViaInterna, bool? somenteVersaoAtual,
            string? classe = null, string? localChave = null,
            bool? incluirJaForaDoDetalhe = null,
            int? page = null, int? pageSize = null, string? ordenar = null,
            CancellationToken ct = default)
    {
        var (campos, pagina, tamanho) = Consulta(ordenar,
            ["gravidade", "score", "extensao", "distanciaMaxima", "razao", "excesso",
             "linha", "atualizadoEmUtc"],
            "-gravidade,-score", page, pageSize, 50);
        var query = FiltrarProblemasTracado(busca, gravidade, status, linhaId,
            padraoVersaoId, provavelViaInterna, somenteVersaoAtual,
            classe, localChave, incluirJaForaDoDetalhe);
        var total = await query.CountAsync(ct);
        var itens = await ProjetarProblemasTracado(
            OrdenarProblemasTracado(query, campos)
                .Skip((pagina - 1) * tamanho).Take(tamanho)).ToListAsync(ct);
        return ConsultaAdmin.Paginar(
            itens.Select(x => ArredondarProblema(x)).ToList(), pagina, tamanho, total);
    }

    internal IQueryable<AuditoriaTracadoProblema> FiltrarProblemasTracado(
        string? busca, string? gravidade, string? status, Guid? linhaId,
        Guid? padraoVersaoId, bool? provavelViaInterna, bool? somenteVersaoAtual,
        string? classe = null, string? localChave = null,
        bool? incluirJaForaDoDetalhe = null)
    {
        var query = db.AuditoriaTracadoProblemas.AsNoTracking();
        if (!(incluirJaForaDoDetalhe ?? false))
            query = query.Where(x => !x.JaForaDoDetalhe);
        if (!string.IsNullOrWhiteSpace(classe))
        {
            var filtro = ClassesProblemaTracado.Normalizar(classe)
                ?? throw Erro(400,
                    "classe deve ser FORA_DA_RUA, CORTE_PROVAVEL ou SEM_CONEXAO_NA_MALHA.",
                    "classe_invalida");
            query = query.Where(x => x.Classe == filtro.Classe
                && x.JaForaDoDetalhe == filtro.JaForaDoDetalhe);
        }
        if (!string.IsNullOrWhiteSpace(localChave))
        {
            var chave = localChave.Trim();
            query = query.Where(x => x.LocalChave == chave);
        }
        if (somenteVersaoAtual ?? true)
            query = query.Where(x =>
                x.PadraoVersao.PadraoOperacional.VersaoAtualId == x.PadraoVersaoId);
        if (!string.IsNullOrWhiteSpace(gravidade))
        {
            var filtro = GravidadesProblemaTracado.Normalizar(gravidade)
                ?? throw Erro(400,
                    "gravidade deve ser FORTE, MEDIO ou DETALHE.", "gravidade_invalida");
            query = query.Where(x => x.Gravidade == filtro);
        }
        if (!string.IsNullOrWhiteSpace(status))
        {
            var filtro = StatusProblemaTracado.Normalizar(status)
                ?? throw Erro(400, "status deve ser ABERTO ou ACEITO.", "status_invalido");
            query = query.Where(x => x.Status == filtro);
        }
        if (linhaId.HasValue)
            query = query.Where(x =>
                x.PadraoVersao.PadraoOperacional.Sentido.LinhaId == linhaId.Value);
        if (padraoVersaoId.HasValue)
            query = query.Where(x => x.PadraoVersaoId == padraoVersaoId.Value);
        if (provavelViaInterna.HasValue)
            query = query.Where(x => x.ProvavelViaInterna == provavelViaInterna.Value);
        var padrao = ConsultaAdmin.PadraoBusca(busca);
        if (padrao is not null)
            query = query.Where(x =>
                EF.Functions.ILike(x.PadraoVersao.PadraoOperacional.Sentido.Linha.Codigo,
                    padrao, "\\")
                || EF.Functions.ILike(
                    x.PadraoVersao.PadraoOperacional.Sentido.Linha.Nome.ToLower()
                        .Replace("á", "a").Replace("à", "a").Replace("ã", "a").Replace("â", "a")
                        .Replace("é", "e").Replace("ê", "e").Replace("í", "i")
                        .Replace("ó", "o").Replace("ô", "o").Replace("õ", "o")
                        .Replace("ú", "u").Replace("ü", "u").Replace("ç", "c"), padrao, "\\")
                || (x.RuaMaisProxima != null
                    && EF.Functions.ILike(x.RuaMaisProxima, padrao, "\\")));
        return query;
    }

    // Ordenacao sobre a entidade, antes da projecao, no mesmo cuidado
    // das demais listas: ordenar sobre o DTO nao traduz para SQL.
    internal IQueryable<AuditoriaTracadoProblema> OrdenarProblemasTracado(
        IQueryable<AuditoriaTracadoProblema> query,
        IReadOnlyList<CampoOrdenacaoAdmin> campos)
    {
        var seletores = new Dictionary<string, Expression<Func<AuditoriaTracadoProblema, object>>>
        {
            ["gravidade"] = x => x.NivelGravidade,
            ["score"] = x => x.Score,
            ["extensao"] = x => x.ExtensaoMetros,
            ["distanciaMaxima"] = x => x.DistanciaMaximaMetros,
            ["razao"] = x => x.RazaoCaminhoMalha ?? 0,
            ["excesso"] = x => x.ExcessoMetros ?? 0,
            ["linha"] = x => x.PadraoVersao.PadraoOperacional.Sentido.Linha.Codigo,
            ["atualizadoEmUtc"] = x => x.AtualizadoEmUtc
        };
        return ConsultaAdmin.AplicarOrdenacao(query, campos, seletores, x => x.Id);
    }

    internal IQueryable<ProblemaTracadoAdminResposta> ProjetarProblemasTracado(
        IQueryable<AuditoriaTracadoProblema> query) =>
        query.Select(x => new ProblemaTracadoAdminResposta(
            x.Id, x.ExecucaoId, x.PadraoVersaoId,
            x.PadraoVersao.PadraoOperacionalId,
            x.PadraoVersao.PadraoOperacional.SentidoId,
            x.PadraoVersao.PadraoOperacional.Sentido.Nome,
            x.PadraoVersao.PadraoOperacional.Sentido.LinhaId,
            x.PadraoVersao.PadraoOperacional.Sentido.Linha.Codigo,
            x.PadraoVersao.PadraoOperacional.Sentido.Linha.Nome,
            x.PadraoVersao.PadraoOperacional.Sentido.Linha.Modal.Nome,
            x.PadraoVersao.PadraoOperacional.VersaoAtualId == x.PadraoVersaoId,
            x.Gravidade, x.Classe, x.JaForaDoDetalhe,
            x.RazaoCaminhoMalha, x.ExcessoMetros, x.DesvioDaRotaMetros,
            x.CaminhoRuaMetros, x.SemRotaAteTeto, x.FracaoTransicao,
            x.ProvavelTransicaoTerminal, x.ProvavelTunel, x.LocalChave,
            x.Status,
            x.DistanciaMaximaMetros, x.DistanciaMediaMetros, x.ExtensaoMetros,
            x.InicioMetros, x.FimMetros, x.Score,
            x.Centro.Y, x.Centro.X, x.PiorPonto.Y, x.PiorPonto.X,
            x.RuaMaisProxima, x.TipoRuaMaisProxima,
            x.ProvavelViaInterna, x.FracaoViaInterna,
            new ParadaVizinhaAuditoriaAdminResposta(
                x.ParadaAnteriorId, x.ParadaAnteriorNome, x.ParadaAnteriorOrdem),
            new ParadaVizinhaAuditoriaAdminResposta(
                x.ParadaSeguinteId, x.ParadaSeguinteNome, x.ParadaSeguinteOrdem),
            x.CriadoEmUtc, x.AtualizadoEmUtc,
            x.AceitoEmUtc, x.AceitoPor, x.JustificativaAceite));

    private static ProblemaTracadoAdminResposta ArredondarProblema(
        ProblemaTracadoAdminResposta item) => item with
    {
        CentroLatitude = Arredondar(item.CentroLatitude),
        CentroLongitude = Arredondar(item.CentroLongitude),
        PiorLatitude = Arredondar(item.PiorLatitude),
        PiorLongitude = Arredondar(item.PiorLongitude)
    };

    // Problemas agrupados por local, do local com maior razao/excesso
    // para o menor: e a primeira tela da auditoria, porque a rede
    // resume em poucos locais. Ja-fora entra na contagem do local
    // como marca, sem inflar os abertos exibidos por padrao.
    public async Task<IReadOnlyList<LocalAuditoriaTracadoAdminResposta>>
        ListarLocaisAuditoriaTracadoAsync(
            string? status, bool? somenteVersaoAtual, CancellationToken ct = default)
    {
        var query = db.AuditoriaTracadoProblemas.AsNoTracking();
        if (somenteVersaoAtual ?? true)
            query = query.Where(x =>
                x.PadraoVersao.PadraoOperacional.VersaoAtualId == x.PadraoVersaoId);
        if (!string.IsNullOrWhiteSpace(status))
        {
            var filtro = StatusProblemaTracado.Normalizar(status)
                ?? throw Erro(400, "status deve ser ABERTO ou ACEITO.", "status_invalido");
            query = query.Where(x => x.Status == filtro);
        }
        var linhas = await query.Select(x => new
        {
            x.LocalChave,
            Latitude = x.Centro.Y,
            Longitude = x.Centro.X,
            x.Status,
            x.Classe,
            x.JaForaDoDetalhe,
            x.RazaoCaminhoMalha,
            x.ExcessoMetros,
            x.DistanciaMaximaMetros,
            x.ProvavelTransicaoTerminal,
            x.ProvavelTunel,
            CodigoLinha = x.PadraoVersao.PadraoOperacional.Sentido.Linha.Codigo
        }).ToListAsync(ct);
        return linhas.GroupBy(x => x.LocalChave)
            .Select(g => new LocalAuditoriaTracadoAdminResposta(
                g.Key,
                Arredondar(g.Average(x => x.Latitude)),
                Arredondar(g.Average(x => x.Longitude)),
                g.Count(),
                g.Count(x => x.Status == StatusProblemaTracado.Aberto),
                g.Count(x => x.Status == StatusProblemaTracado.Aceito),
                g.Count(x => x.Classe == ClassesProblemaTracado.ForaDaRua
                    && !x.JaForaDoDetalhe),
                g.Count(x => x.Classe == ClassesProblemaTracado.CorteProvavel),
                g.Count(x => x.Classe == ClassesProblemaTracado.SemConexaoNaMalha),
                g.Count(x => x.JaForaDoDetalhe),
                g.Select(x => x.CodigoLinha).Distinct().Count(),
                g.Max(x => x.RazaoCaminhoMalha),
                g.Max(x => x.ExcessoMetros),
                Math.Round(g.Max(x => x.DistanciaMaximaMetros), 1),
                g.Any(x => x.ProvavelTransicaoTerminal),
                g.Any(x => x.ProvavelTunel),
                g.Select(x => x.CodigoLinha).Distinct()
                    .OrderBy(x => x, StringComparer.Ordinal).ToArray()))
            .OrderByDescending(x => x.RazaoMaxima ?? 0)
            .ThenByDescending(x => x.ExcessoMaximoMetros ?? 0)
            .ThenByDescending(x => x.Abertos)
            .ThenBy(x => x.LocalChave, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<ProblemaTracadoAdminResposta> BuscarProblemaTracadoAsync(
        Guid problemaId, CancellationToken ct = default)
    {
        var item = await ProjetarProblemasTracado(
                db.AuditoriaTracadoProblemas.AsNoTracking().Where(x => x.Id == problemaId))
            .SingleOrDefaultAsync(ct)
            ?? throw Erro(404, "Problema de traçado não encontrado.",
                "problema_tracado_nao_encontrado");
        var geometrias = await db.AuditoriaTracadoProblemas.AsNoTracking()
            .Where(x => x.Id == problemaId)
            .Select(x => new { x.GeometriaTrecho, x.GeometriaRuaSugerida })
            .SingleAsync(ct);
        return ArredondarProblema(item) with
        {
            GeometriaTrecho = GeoJson(geometrias.GeometriaTrecho),
            GeometriaRuaSugerida = GeoJson(geometrias.GeometriaRuaSugerida)
        };
    }

    private static GeometriaGeoJsonAdmin? GeoJson(LineString? geometria) =>
        geometria is null ? null : new GeometriaGeoJsonAdmin("LineString",
            geometria.Coordinates.Select(c => new[] { Arredondar(c.X), Arredondar(c.Y) })
                .ToArray());

    // Aceitar e a decisao de que o trecho fora da rua e real (via
    // interna de terminal, tunel): some da lista de abertos e a
    // reimportacao do mesmo tracado nao reabre. Reabrir volta para
    // ABERTO. Os dois gravam auditoria na mesma transacao.
    public Task<ProblemaTracadoAdminResposta> AceitarProblemaTracadoAsync(
        Guid problemaId, DecisaoProblemaTracadoAdminRequest body, string? ator,
        CancellationToken ct = default) =>
        DecidirProblemaTracadoAsync(problemaId, body, ator, aceitar: true, ct);

    public Task<ProblemaTracadoAdminResposta> ReabrirProblemaTracadoAsync(
        Guid problemaId, DecisaoProblemaTracadoAdminRequest body, string? ator,
        CancellationToken ct = default) =>
        DecidirProblemaTracadoAsync(problemaId, body, ator, aceitar: false, ct);

    private async Task<ProblemaTracadoAdminResposta> DecidirProblemaTracadoAsync(
        Guid problemaId, DecisaoProblemaTracadoAdminRequest body, string? ator,
        bool aceitar, CancellationToken ct)
    {
        var justificativa = ValidarJustificativa(body.Justificativa);
        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        var problema = await db.AuditoriaTracadoProblemas
            .FromSqlInterpolated(
                $"SELECT * FROM \"AuditoriaTracadoProblemas\" WHERE \"Id\" = {problemaId} FOR UPDATE")
            .SingleOrDefaultAsync(ct)
            ?? throw Erro(404, "Problema de traçado não encontrado.",
                "problema_tracado_nao_encontrado");
        var statusAnterior = problema.Status;
        var statusNovo = aceitar ? StatusProblemaTracado.Aceito : StatusProblemaTracado.Aberto;
        if (statusAnterior == statusNovo)
            throw Erro(409,
                aceitar ? "Problema já está aceito." : "Problema já está aberto.",
                "status_ja_aplicado");
        var agora = _clock.GetUtcNow();
        problema.Status = statusNovo;
        problema.AtualizadoEmUtc = agora;
        if (aceitar)
        {
            problema.AceitoEmUtc = agora;
            problema.AceitoPor = ValidarAtor(ator);
            problema.JustificativaAceite = justificativa;
        }
        else
        {
            problema.AceitoEmUtc = null;
            problema.AceitoPor = null;
            problema.JustificativaAceite = null;
        }
        var contexto = await db.PadroesVersoes.AsNoTracking()
            .Where(x => x.Id == problema.PadraoVersaoId)
            .Select(x => new
            {
                x.PadraoOperacionalId,
                LinhaId = x.PadraoOperacional.Sentido.LinhaId
            }).SingleAsync(ct);
        db.AuditoriaAdminEstrutura.Add(new AuditoriaAdminEstrutura
        {
            Id = Guid.NewGuid(),
            CriadoEmUtc = agora,
            Ator = ValidarAtor(ator),
            Acao = aceitar
                ? AcoesAuditoriaAdminEstrutura.ProblemaTracadoAceito
                : AcoesAuditoriaAdminEstrutura.ProblemaTracadoReaberto,
            EntidadeTipo = "PROBLEMA_TRACADO",
            EntidadeId = problema.Id,
            LinhaId = contexto.LinhaId,
            PadraoOperacionalId = contexto.PadraoOperacionalId,
            PadraoVersaoAnteriorId = problema.PadraoVersaoId,
            Antes = JsonSerializer.Serialize(new { status = statusAnterior }),
            Depois = JsonSerializer.Serialize(new
            {
                status = statusNovo,
                problema.Gravidade,
                problema.ExtensaoMetros,
                problema.DistanciaMaximaMetros
            }),
            Justificativa = justificativa
        });
        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);
        return await BuscarProblemaTracadoAsync(problemaId, ct);
    }
}
