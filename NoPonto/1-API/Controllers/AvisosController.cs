using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Avisos;
using NoPonto.Application.DTOs.Avisos;

namespace NoPonto.API.Controllers;

// Leitura publica de versao do app e avisos vigentes.
[ApiController]
public sealed class AvisosController(AvisosService avisos) : ControllerBase
{
    [HttpGet("app/versao")]
    [ProducesResponseType<AppVersaoDto>(200)]
    public ActionResult<AppVersaoDto> Versao() => Ok(avisos.ObterVersao());

    [HttpGet("avisos")]
    [ProducesResponseType<IReadOnlyList<AvisoDto>>(200)]
    public async Task<ActionResult<IReadOnlyList<AvisoDto>>> Listar(CancellationToken ct) =>
        Ok(await avisos.ListarAtivosAsync(ct));
}
