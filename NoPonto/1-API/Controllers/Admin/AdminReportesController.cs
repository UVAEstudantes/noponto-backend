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
        [FromQuery] string? busca = null, [FromQuery] string? categoria = null,
        [FromQuery] string? versao = null, [FromQuery] string? contexto = null,
        [FromQuery] string? prioridade = null,
        CancellationToken ct = default)
    {
        var filtro = new FiltroReportesAdmin(
            estado, tipo, busca, categoria, versao, contexto, prioridade);
        var (itens, total) = await reportes.ListarAsync(pagina, tamanho, filtro, ct);
        Response.Headers["X-Total-Count"] = total.ToString();
        return Ok(itens);
    }

    // Detalhe com diagnostico completo, conversa, historico de triagem e
    // duplicados sugeridos.
    [HttpGet("{id:guid}")]
    [ProducesResponseType<ReporteAdminDetalheDto>(200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<ReporteAdminDetalheDto>> Detalhe(
        Guid id, CancellationToken ct)
    {
        var detalhe = await reportes.DetalheAsync(id, ct);
        return detalhe is null ? NotFound() : Ok(detalhe);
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

    // Triagem: prioridade, tags e nota interna. Campo nulo mantem o atual.
    [HttpPatch("{id:guid}/triagem")]
    [ProducesResponseType<ReporteAdminDto>(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<ReporteAdminDto>> Triagem(
        Guid id, [FromBody] TriagemReporteRequest pedido, CancellationToken ct)
    {
        var (reporte, erros) = await reportes.TriagemAsync(id, pedido, ct);
        if (erros.Count > 0)
            return BadRequest(new { erros });
        return reporte is null ? NotFound() : Ok(reporte);
    }

    // Responde na conversa do reporte e tenta o push a instalacao. A
    // resposta fica guardada mesmo sem token de push, para o usuario
    // reler em "meus reportes".
    [HttpPost("{id:guid}/responder")]
    [ProducesResponseType<ReporteAdminDto>(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(404)]
    [ProducesResponseType(502)]
    public async Task<ActionResult<ReporteAdminDto>> Responder(
        Guid id, [FromBody] ResponderReporteRequest pedido, CancellationToken ct)
    {
        var (reporte, status) = await reportes.ResponderAsync(id, pedido.Mensagem, ct);
        return status switch
        {
            "ok" => Ok(reporte),
            "mensagem_invalida" => BadRequest(new { erro = status }),
            "nao_encontrado" => NotFound(new { erro = status }),
            _ => StatusCode(502, new { erro = status }),
        };
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(204)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Remover(Guid id, CancellationToken ct) =>
        await reportes.RemoverAsync(id, ct) ? NoContent() : NotFound();
}
