using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Avisos;
using NoPonto.Application.DTOs.Avisos;

namespace NoPonto.API.Controllers.Admin;

// Registro da versao anunciada do app, chamado pelo CI de APK ao
// publicar release de producao. Protegido pela chave de admin (ou
// sessao do painel), como o resto de /admin. Idempotente por versao:
// repetir a chamada nao dispara push de novo.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/app-versao")]
public sealed class AdminAppVersaoController(AvisosService avisos) : ControllerBase
{
    [HttpPost]
    [ProducesResponseType<AppVersaoAnunciadaDto>(200)]
    [ProducesResponseType(400)]
    public async Task<ActionResult<AppVersaoAnunciadaDto>> Anunciar(
        [FromBody] AnunciarAppVersaoRequest pedido, CancellationToken ct)
    {
        var (resultado, erros) = await avisos.AnunciarVersaoAsync(pedido, ct);
        if (resultado is null)
            return BadRequest(new { erros });
        return Ok(resultado);
    }
}
