using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.Compartilhado;
using NoPonto.Application.DTOs.PoisPublicos;
using NoPonto.Application.Pois;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.AdminEstrutura;

// Curadoria de POI no painel admin: lista paginada, edicao que marca
// o registro como manual (importacao nao sobrescreve depois) e
// cadastro manual do que a fonte nao tem.
public sealed partial class AdminEstruturaService
{
    public async Task<IReadOnlyList<CategoriaPoiAdminResposta>> ListarCategoriasPoiAsync(
        CancellationToken ct = default)
    {
        var contagens = await db.Pois.AsNoTracking()
            .GroupBy(x => x.Categoria)
            .Select(g => new { Categoria = g.Key, Qtd = g.Count() })
            .ToDictionaryAsync(x => x.Categoria, x => x.Qtd, ct);
        return CategoriasPoi.Todas
            .Select(x => new CategoriaPoiAdminResposta(
                x.Categoria, x.Prioridade, x.RaioMetros,
                contagens.GetValueOrDefault(x.Categoria)))
            .ToArray();
    }

    // Ordenacao permitida: nome, categoria, prioridade, atualizadoEmUtc.
    // Padrao "prioridade,nome".
    public async Task<PaginacaoRespostaDTO<PoiAdminResposta>> ListarPoisAdminAsync(
        string? busca, string? categoria, string? statusCuradoria, string? origem,
        bool? destaque, int? page, int? pageSize, string? ordenar,
        CancellationToken ct = default)
    {
        var (campos, pagina, tamanho) = Consulta(ordenar,
            ["nome", "categoria", "prioridade", "atualizadoEmUtc"],
            "prioridade,nome", page, pageSize, 50);
        var query = FiltrarPoisAdmin(busca, categoria, statusCuradoria, origem, destaque);
        var total = await query.CountAsync(ct);
        var itens = await ProjetarPoisAdmin(
            OrdenarPoisAdmin(query, campos)
                .Skip((pagina - 1) * tamanho).Take(tamanho)).ToListAsync(ct);
        return ConsultaAdmin.Paginar(
            itens.Select(ArredondarPoi).ToList(), pagina, tamanho, total);
    }

    internal IQueryable<Poi> FiltrarPoisAdmin(
        string? busca, string? categoria, string? statusCuradoria, string? origem,
        bool? destaque)
    {
        var query = db.Pois.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(categoria))
        {
            var definicao = CategoriasPoi.Buscar(categoria)
                ?? throw Erro(400, "categoria fora da lista fechada de POIs.",
                    "categoria_invalida");
            query = query.Where(x => x.Categoria == definicao.Categoria);
        }
        if (!string.IsNullOrWhiteSpace(statusCuradoria))
        {
            var filtro = StatusCuradoriaPoi.Normalizar(statusCuradoria)
                ?? throw Erro(400,
                    "statusCuradoria deve ser ATIVO, OCULTO ou SUMIDO_OSM.",
                    "status_curadoria_invalido");
            query = query.Where(x => x.StatusCuradoria == filtro);
        }
        if (!string.IsNullOrWhiteSpace(origem))
        {
            var filtro = origem.Trim().ToUpperInvariant();
            if (filtro is not (OrigensPoi.Osm or OrigensPoi.Manual))
                throw Erro(400, "origem deve ser OSM ou MANUAL.", "origem_invalida");
            query = query.Where(x => x.Origem == filtro);
        }
        if (destaque.HasValue)
            query = query.Where(x => x.Destaque == destaque.Value);
        var padrao = ConsultaAdmin.PadraoBusca(busca);
        if (padrao is not null)
            query = query.Where(x => EF.Functions.ILike(x.Nome.ToLower()
                .Replace("á", "a").Replace("à", "a").Replace("ã", "a").Replace("â", "a")
                .Replace("é", "e").Replace("ê", "e").Replace("í", "i")
                .Replace("ó", "o").Replace("ô", "o").Replace("õ", "o")
                .Replace("ú", "u").Replace("ü", "u").Replace("ç", "c"), padrao, "\\"));
        return query;
    }

    internal IQueryable<Poi> OrdenarPoisAdmin(
        IQueryable<Poi> query, IReadOnlyList<CampoOrdenacaoAdmin> campos)
    {
        var seletores = new Dictionary<string, Expression<Func<Poi, object>>>
        {
            ["nome"] = x => x.Nome,
            ["categoria"] = x => x.Categoria,
            ["prioridade"] = x => x.Prioridade,
            ["atualizadoEmUtc"] = x => x.UpdatedAt ?? x.CreatedAt
        };
        return ConsultaAdmin.AplicarOrdenacao(query, campos, seletores, x => x.Id);
    }

    internal IQueryable<PoiAdminResposta> ProjetarPoisAdmin(IQueryable<Poi> query) =>
        query.Select(x => new PoiAdminResposta(
            x.Id, x.Nome, x.Categoria, x.Prioridade, x.Destaque,
            x.Localizacao.Y, x.Localizacao.X, x.Origem,
            x.OsmTipo, x.OsmId, x.OsmNome, x.OsmCategoria,
            x.StatusCuradoria, x.EditadoManualmente,
            x.UltimaVezVistoOsmEmUtc,
            db.PoiParadas.Count(p => p.PoiId == x.Id),
            x.CreatedAt, x.UpdatedAt));

    private static PoiAdminResposta ArredondarPoi(PoiAdminResposta item) => item with
    {
        Latitude = Arredondar(item.Latitude),
        Longitude = Arredondar(item.Longitude)
    };

    public async Task<PoiAdminResposta> BuscarPoiAdminAsync(
        Guid poiId, CancellationToken ct = default)
    {
        var item = await ProjetarPoisAdmin(
                db.Pois.AsNoTracking().Where(x => x.Id == poiId))
            .SingleOrDefaultAsync(ct)
            ?? throw Erro(404, "POI não encontrado.", "poi_nao_encontrado");
        return ArredondarPoi(item);
    }

    public async Task<PoiAdminResposta> EditarPoiAdminAsync(
        Guid poiId, EditarPoiAdminRequest body, string? ator,
        CancellationToken ct = default)
    {
        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        var poi = await db.Pois
            .FromSqlInterpolated($"SELECT * FROM \"Pois\" WHERE \"Id\" = {poiId} FOR UPDATE")
            .SingleOrDefaultAsync(ct)
            ?? throw Erro(404, "POI não encontrado.", "poi_nao_encontrado");
        var antes = new
        {
            poi.Nome, poi.Categoria, poi.Prioridade, poi.Destaque, poi.StatusCuradoria,
            latitude = Arredondar(poi.Localizacao.Y),
            longitude = Arredondar(poi.Localizacao.X)
        };
        if (body.Nome is not null)
        {
            var nome = body.Nome.Trim();
            if (nome.Length is < 2 or > 240)
                throw Erro(400, "nome deve ter de 2 a 240 caracteres.", "nome_invalido");
            poi.Nome = nome;
        }
        if (body.Categoria is not null)
        {
            var definicao = CategoriasPoi.Buscar(body.Categoria)
                ?? throw Erro(400, "categoria fora da lista fechada de POIs.",
                    "categoria_invalida");
            poi.Categoria = definicao.Categoria;
            if (body.Prioridade is null) poi.Prioridade = definicao.Prioridade;
        }
        if (body.Prioridade is not null)
        {
            if (body.Prioridade is < 1 or > 3)
                throw Erro(400, "prioridade deve ser 1, 2 ou 3.", "prioridade_invalida");
            poi.Prioridade = body.Prioridade.Value;
        }
        if (body.Destaque is not null) poi.Destaque = body.Destaque.Value;
        if (body.StatusCuradoria is not null)
            poi.StatusCuradoria = StatusCuradoriaPoi.Normalizar(body.StatusCuradoria)
                ?? throw Erro(400,
                    "statusCuradoria deve ser ATIVO, OCULTO ou SUMIDO_OSM.",
                    "status_curadoria_invalido");
        var mudouPosicaoOuCategoria = body.Latitude is not null
            || body.Longitude is not null || body.Categoria is not null
            || body.StatusCuradoria is not null;
        if (body.Latitude is not null || body.Longitude is not null)
        {
            ValidarCoordenadas(body.Latitude, body.Longitude);
            poi.Localizacao = Ponto(body.Longitude!.Value, body.Latitude!.Value);
        }
        // Edicao do painel marca o POI: a proxima importacao atualiza
        // so o espelho da fonte e nao desfaz a curadoria.
        poi.EditadoManualmente = true;
        poi.UpdatedAt = _clock.GetUtcNow().UtcDateTime;
        db.AuditoriaAdminEstrutura.Add(new AuditoriaAdminEstrutura
        {
            Id = Guid.NewGuid(),
            CriadoEmUtc = _clock.GetUtcNow(),
            Ator = ValidarAtor(ator),
            Acao = AcoesAuditoriaAdminEstrutura.PoiEditado,
            EntidadeTipo = "POI",
            EntidadeId = poi.Id,
            Antes = JsonSerializer.Serialize(antes),
            Depois = JsonSerializer.Serialize(new
            {
                poi.Nome, poi.Categoria, poi.Prioridade, poi.Destaque, poi.StatusCuradoria,
                latitude = Arredondar(poi.Localizacao.Y),
                longitude = Arredondar(poi.Localizacao.X)
            }),
            Justificativa = "Curadoria de POI pelo painel admin."
        });
        await db.SaveChangesAsync(ct);
        if (mudouPosicaoOuCategoria)
            await LigacoesPoiParada.RecalcularAsync(db, ct);
        await transacao.CommitAsync(ct);
        return await BuscarPoiAdminAsync(poiId, ct);
    }

    public async Task<PoiAdminResposta> CriarPoiManualAdminAsync(
        NovoPoiManualAdminRequest body, string? ator, CancellationToken ct = default)
    {
        var nome = body.Nome?.Trim();
        if (string.IsNullOrWhiteSpace(nome) || nome.Length is < 2 or > 240)
            throw Erro(400, "nome deve ter de 2 a 240 caracteres.", "nome_invalido");
        var definicao = CategoriasPoi.Buscar(body.Categoria)
            ?? throw Erro(400, "categoria fora da lista fechada de POIs.",
                "categoria_invalida");
        ValidarCoordenadas(body.Latitude, body.Longitude);
        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        var agora = _clock.GetUtcNow();
        var poi = new Poi
        {
            Id = Guid.NewGuid(),
            Nome = nome,
            Categoria = definicao.Categoria,
            Prioridade = definicao.Prioridade,
            Destaque = body.Destaque,
            Localizacao = Ponto(body.Longitude!.Value, body.Latitude!.Value),
            Origem = OrigensPoi.Manual,
            StatusCuradoria = StatusCuradoriaPoi.Ativo,
            EditadoManualmente = true,
            CreatedAt = agora.UtcDateTime,
            UpdatedAt = agora.UtcDateTime
        };
        db.Pois.Add(poi);
        db.AuditoriaAdminEstrutura.Add(new AuditoriaAdminEstrutura
        {
            Id = Guid.NewGuid(),
            CriadoEmUtc = agora,
            Ator = ValidarAtor(ator),
            Acao = AcoesAuditoriaAdminEstrutura.PoiCriadoManual,
            EntidadeTipo = "POI",
            EntidadeId = poi.Id,
            Depois = JsonSerializer.Serialize(new
            {
                poi.Nome, poi.Categoria,
                latitude = Arredondar(poi.Localizacao.Y),
                longitude = Arredondar(poi.Localizacao.X)
            }),
            Justificativa = "POI manual cadastrado pelo painel admin."
        });
        await db.SaveChangesAsync(ct);
        await LigacoesPoiParada.RecalcularAsync(db, ct);
        await transacao.CommitAsync(ct);
        return await BuscarPoiAdminAsync(poi.Id, ct);
    }
}
