using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Avisos;
using NoPonto.Application.DTOs.Avisos;

namespace NoPonto.API.Controllers.Admin;

// Administracao de avisos exibidos no app. Protegido pela chave de admin.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/avisos")]
public sealed class AdminAvisosController(AvisosService avisos) : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<AvisoAdminDto>>(200)]
    public async Task<ActionResult<IReadOnlyList<AvisoAdminDto>>> Listar(CancellationToken ct) =>
        Ok(await avisos.ListarTodosAsync(ct));

    [HttpPost]
    [ProducesResponseType<AvisoAdminDto>(201)]
    [ProducesResponseType(400)]
    public async Task<ActionResult<AvisoAdminDto>> Criar(
        [FromBody] CriarAvisoRequest pedido, CancellationToken ct)
    {
        var (aviso, erros) = await avisos.CriarAsync(pedido, ct);
        if (aviso is null)
            return BadRequest(new { erros });
        return Created($"/admin/avisos/{aviso.Id}", aviso);
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(204)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Remover(Guid id, CancellationToken ct) =>
        await avisos.RemoverAsync(id, ct) ? NoContent() : NotFound();
}
