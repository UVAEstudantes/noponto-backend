using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NoPonto.Application.AdminEstrutura;
using NoPonto.Application.DTOs.PoisPublicos;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Pois;

// Flag da leitura publica de POI. Desligada por padrao: o endpoint
// responde 404 ate a base ser importada e revisada no painel.
// Ligar com Pois__Enabled=true no ambiente.
public sealed class PoisOptions
{
    public bool Enabled { get; set; }
    public int TetoPorVersao { get; set; } = 300;
}

// Leitura de POI da tela da linha: POIs ligados as paradas da versao
// pedida, ordenados pela ordem do itinerario. A ligacao POI-parada e
// recalculada em lote; aqui so casa com a ocorrencia da versao, entao
// versao nova ou outro sentido ja vem certo sem religar nada.
public sealed class PoisPublicosService(
    TransporteDbContext db, IOptions<PoisOptions>? options = null)
{
    private readonly PoisOptions _options = options?.Value ?? new PoisOptions();

    public bool Habilitado => _options.Enabled;

    public Task<PoisPorPadraoVersaoResposta> PorPadraoVersaoAsync(
        Guid padraoVersaoId, string? categoria, int? limite,
        CancellationToken ct = default)
    {
        if (!_options.Enabled)
            throw new AdminEstruturaException(404, "POIs não habilitados.", "pois_desligados");
        return PorPadraoVersaoInternoAsync(
            padraoVersaoId, categoria, limite, admin: false, ct);
    }

    // Leitura do painel admin para revisar os POIs de uma linha antes de
    // ligar a flag publica: nao depende de Pois:Enabled e inclui o
    // oculto (marcado pelo status), fora so o sumido da fonte.
    public Task<PoisPorPadraoVersaoResposta> PorPadraoVersaoAdminAsync(
        Guid padraoVersaoId, string? categoria, int? limite,
        CancellationToken ct = default) =>
        PorPadraoVersaoInternoAsync(
            padraoVersaoId, categoria, limite, admin: true, ct);

    private async Task<PoisPorPadraoVersaoResposta> PorPadraoVersaoInternoAsync(
        Guid padraoVersaoId, string? categoria, int? limite, bool admin,
        CancellationToken ct)
    {
        var teto = admin ? 1000 : Math.Clamp(_options.TetoPorVersao, 1, 1000);
        var tamanho = limite ?? teto;
        if (tamanho is < 1 or > 1000)
            throw new AdminEstruturaException(400,
                "limite deve ficar entre 1 e 1000.", "limite_invalido");
        tamanho = Math.Min(tamanho, teto);
        string? filtroCategoria = null;
        if (!string.IsNullOrWhiteSpace(categoria))
            filtroCategoria = CategoriasPoi.Buscar(categoria)?.Categoria
                ?? throw new AdminEstruturaException(400,
                    "categoria fora da lista fechada de POIs.", "categoria_invalida");
        var versaoExiste = await db.PadroesVersoes.AsNoTracking()
            .AnyAsync(x => x.Id == padraoVersaoId, ct);
        if (!versaoExiste)
            throw new AdminEstruturaException(404,
                "Versão do padrão não encontrada.", "versao_nao_encontrada");

        var query = ConsultaPorPadraoVersao(padraoVersaoId, filtroCategoria, admin);
        var total = await query.CountAsync(ct);
        var itens = await query.Take(tamanho).ToListAsync(ct);
        return new PoisPorPadraoVersaoResposta(
            padraoVersaoId, total, total > itens.Count,
            itens.Select(x => x with
            {
                Latitude = Math.Round(x.Latitude, 7, MidpointRounding.AwayFromZero),
                Longitude = Math.Round(x.Longitude, 7, MidpointRounding.AwayFromZero),
                DistanciaAproximadaMetros = Math.Round(x.DistanciaAproximadaMetros),
                DistanciaAPeMetros = x.DistanciaAPeMetros.HasValue
                    ? Math.Round(x.DistanciaAPeMetros.Value) : null
            }).ToArray());
    }

    // Um POI pode estar perto de duas paradas da mesma versao: fica a
    // ocorrencia de menor distancia, para a tela nao repetir o POI.
    // A ordenacao final e a ordem da parada no itinerario.
    internal IQueryable<PoiPorPadraoVersaoResposta> ConsultaPorPadraoVersao(
        Guid padraoVersaoId, string? categoria, bool admin = false)
    {
        var ligacoes = db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(o => o.PadraoVersaoId == padraoVersaoId)
            .Join(db.PoiParadas.AsNoTracking(),
                o => o.ParadaId, p => p.ParadaId,
                (o, p) => new { Ocorrencia = o, Ligacao = p })
            .Where(x => x.Ligacao.Poi.Ativo
                && (admin
                    ? x.Ligacao.Poi.StatusCuradoria != StatusCuradoriaPoi.SumidoOsm
                    : x.Ligacao.Poi.StatusCuradoria == StatusCuradoriaPoi.Ativo));
        if (categoria is not null)
            ligacoes = ligacoes.Where(x => x.Ligacao.Poi.Categoria == categoria);
        return ligacoes
            .Where(x => !ligacoes.Any(y =>
                y.Ligacao.PoiId == x.Ligacao.PoiId
                && (y.Ligacao.DistanciaMetros < x.Ligacao.DistanciaMetros
                    || (y.Ligacao.DistanciaMetros == x.Ligacao.DistanciaMetros
                        && y.Ocorrencia.Ordem < x.Ocorrencia.Ordem))))
            .OrderBy(x => x.Ocorrencia.Ordem)
            .ThenBy(x => x.Ligacao.Poi.Prioridade)
            .ThenBy(x => x.Ligacao.DistanciaMetros)
            .ThenBy(x => x.Ligacao.PoiId)
            .Select(x => new PoiPorPadraoVersaoResposta(
                x.Ligacao.PoiId, x.Ligacao.Poi.Nome, x.Ligacao.Poi.Categoria,
                x.Ligacao.Poi.Prioridade, x.Ligacao.Poi.Destaque,
                x.Ligacao.Poi.Localizacao.Y, x.Ligacao.Poi.Localizacao.X,
                x.Ocorrencia.Id, x.Ocorrencia.Ordem, x.Ocorrencia.ParadaId,
                x.Ocorrencia.Parada.Nome,
                x.Ligacao.DistanciaMetros, x.Ligacao.DistanciaAPeMetros,
                "aproximada", x.Ligacao.Poi.StatusCuradoria));
    }
}
