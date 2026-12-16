using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.DTOs.Reportes;
using NoPonto.Application.Reportes;

namespace NoPonto.API.Controllers;

// Envio publico de reporte de problema pelo app.
[ApiController]
[Route("reportes")]
public sealed class ReportesController(ReportesService reportes) : ControllerBase
{
    [HttpPost]
    [ProducesResponseType<ReporteCriadoDto>(201)]
    [ProducesResponseType(400)]
    public async Task<ActionResult<ReporteCriadoDto>> Criar(
        [FromBody] CriarReporteRequest pedido, CancellationToken ct)
    {
        var (criado, erros) = await reportes.CriarAsync(pedido, ct);
        if (criado is null)
            return BadRequest(new { erros });
        return Created($"/admin/reportes/{criado.Id}", criado);
    }
}
