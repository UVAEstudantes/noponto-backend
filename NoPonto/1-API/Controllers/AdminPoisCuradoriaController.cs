using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.AdminEstrutura;
using NoPonto.Application.DTOs.Compartilhado;
using NoPonto.Application.DTOs.PoisPublicos;
using NoPonto.Application.Pois;

namespace NoPonto.API.Controllers;

// Curadoria de POI do painel admin, em /admin/pois. Protegida pela
// chave de admin ou sessao do painel. O controller legado de POIs
// segue excluido da compilacao; este e o desenho novo, fora da pasta
// Controllers/Admin.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/pois")]
[Produces("application/json")]
[AdminEstruturaErrorFilter]
[ProducesResponseType(typeof(ProblemDetails), 400)]
[ProducesResponseType(typeof(ProblemDetails), 401)]
[ProducesResponseType(typeof(ProblemDetails), 404)]
public sealed class AdminPoisCuradoriaController(
    AdminEstruturaService service, PoisPublicosService poisPorLinha)
    : ControllerBase
{
    private string Ator =>
        HttpContext.Items.TryGetValue("AdminAtor", out var ator) && ator is string texto
            ? texto : "chave";

    /// <summary>Categorias fechadas de POI com prioridade, raio e contagem.</summary>
    [HttpGet("categorias")]
    [ProducesResponseType(typeof(IReadOnlyList<CategoriaPoiAdminResposta>), 200)]
    public async Task<ActionResult<IReadOnlyList<CategoriaPoiAdminResposta>>>
        ListarCategorias(CancellationToken ct) =>
        Ok(await service.ListarCategoriasPoiAsync(ct));

    /// <summary>
    /// POIs paginados. Filtros: busca (nome, sem acento), categoria,
    /// statusCuradoria, origem e destaque. Ordenacao declarativa:
    /// nome, categoria, prioridade, atualizadoEmUtc. Padrao
    /// "prioridade,nome".
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(PaginacaoRespostaDTO<PoiAdminResposta>), 200)]
    public async Task<ActionResult<PaginacaoRespostaDTO<PoiAdminResposta>>> Listar(
        [FromQuery] string? busca, [FromQuery] string? categoria,
        [FromQuery] string? statusCuradoria, [FromQuery] string? origem,
        [FromQuery] bool? destaque, [FromQuery] int? page, [FromQuery] int? pageSize,
        [FromQuery] string? ordenar, CancellationToken ct) =>
        Ok(await service.ListarPoisAdminAsync(busca, categoria, statusCuradoria,
            origem, destaque, page, pageSize, ordenar, ct));

    /// <summary>
    /// POIs ligados às paradas de uma versão do padrão (a linha num
    /// sentido), para revisar no mapa do painel antes de ligar a flag
    /// pública. Inclui o oculto marcado pelo status; cada POI vem uma
    /// vez, na parada mais perto, com a distância aproximada.
    /// </summary>
    [HttpGet("por-padrao-versao/{padraoVersaoId:guid}")]
    [ProducesResponseType(typeof(PoisPorPadraoVersaoResposta), 200)]
    public async Task<ActionResult<PoisPorPadraoVersaoResposta>> PorPadraoVersao(
        Guid padraoVersaoId, [FromQuery] string? categoria,
        [FromQuery] int? limite, CancellationToken ct) =>
        Ok(await poisPorLinha.PorPadraoVersaoAdminAsync(
            padraoVersaoId, categoria, limite, ct));

    /// <summary>POI com origem, espelho da fonte e paradas ligadas.</summary>
    [HttpGet("{poiId:guid}")]
    [ProducesResponseType(typeof(PoiAdminResposta), 200)]
    public async Task<ActionResult<PoiAdminResposta>> Buscar(
        Guid poiId, CancellationToken ct) =>
        Ok(await service.BuscarPoiAdminAsync(poiId, ct));

    /// <summary>
    /// Edita nome, categoria, prioridade, destaque, status de curadoria
    /// e posicao. A edicao marca o POI como manual: importacao em lote
    /// nao sobrescreve depois. Com auditoria.
    /// </summary>
    [HttpPut("{poiId:guid}")]
    [ProducesResponseType(typeof(PoiAdminResposta), 200)]
    public async Task<ActionResult<PoiAdminResposta>> Editar(
        Guid poiId, EditarPoiAdminRequest body, CancellationToken ct) =>
        Ok(await service.EditarPoiAdminAsync(poiId, body, Ator, ct));

    /// <summary>
    /// Cadastra POI manual, do que a fonte nao tem. Nunca e apagado nem
    /// sobrescrito por importacao.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(PoiAdminResposta), 201)]
    public async Task<ActionResult<PoiAdminResposta>> CriarManual(
        NovoPoiManualAdminRequest body, CancellationToken ct)
    {
        var resposta = await service.CriarPoiManualAdminAsync(body, Ator, ct);
        return Created($"/admin/pois/{resposta.PoiId}", resposta);
    }
}
