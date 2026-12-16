using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.DTOs.Reportes;
using NoPonto.Application.Reportes;

namespace NoPonto.API.Controllers.Admin;

// Gestao de reportes do usuario. Protegido pela chave de admin.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/reportes")]
public sealed class AdminReportesController(ReportesService reportes) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<ReporteAdminDto>>(200)]
    public async Task<ActionResult<IReadOnlyList<ReporteAdminDto>>> Listar(
        [FromQuery] int pagina = 1, [FromQuery] int tamanho = 20,
        [FromQuery] string? estado = null, [FromQuery] string? tipo = null,
        CancellationToken ct = default)
    {
        var (itens, total) = await reportes.ListarAsync(pagina, tamanho, estado, tipo, ct);
        Response.Headers["X-Total-Count"] = total.ToString();
        return Ok(itens);
    }

    [HttpPatch("{id:guid}")]
    [ProducesResponseType<ReporteAdminDto>(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<ReporteAdminDto>> AtualizarEstado(
        Guid id, [FromBody] AtualizarEstadoReporteRequest pedido, CancellationToken ct)
    {
        var (reporte, erros) = await reportes.AtualizarEstadoAsync(id, pedido.Estado, ct);
        if (erros.Count > 0)
            return BadRequest(new { erros });
        return reporte is null ? NotFound() : Ok(reporte);
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(204)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Remover(Guid id, CancellationToken ct) =>
        await reportes.RemoverAsync(id, ct) ? NoContent() : NotFound();
}
