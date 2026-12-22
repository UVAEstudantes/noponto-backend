using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.DTOs.PoisPublicos;
using NoPonto.Application.Pois;

namespace NoPonto.API.Controllers;

// Leitura publica de POI da tela da linha, atras da flag
// Pois:Enabled (desligada por padrao, responde 404). Fora da pasta
// Controllers/Admin e sem relacao com o controller legado de POIs,
// que segue excluido da compilacao.
[ApiController]
[Route("pois")]
[Produces("application/json")]
[AdminEstruturaErrorFilter]
[ProducesResponseType(typeof(ProblemDetails), 400)]
[ProducesResponseType(typeof(ProblemDetails), 404)]
public sealed class PoisPublicosController(PoisPublicosService service) : ControllerBase
{
    /// <summary>
    /// POIs ligados as paradas da versao do padrao, ordenados pela
    /// ordem do itinerario, com a parada de descida e a distancia
    /// aproximada. Filtro opcional por categoria e teto de itens.
    /// </summary>
    [HttpGet("por-padrao-versao/{padraoVersaoId:guid}")]
    [ProducesResponseType(typeof(PoisPorPadraoVersaoResposta), 200)]
    public async Task<ActionResult<PoisPorPadraoVersaoResposta>> PorPadraoVersao(
        Guid padraoVersaoId, [FromQuery] string? categoria, [FromQuery] int? limite,
        CancellationToken ct) =>
        Ok(await service.PorPadraoVersaoAsync(padraoVersaoId, categoria, limite, ct));
}
