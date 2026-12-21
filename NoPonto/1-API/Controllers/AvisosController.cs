using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Avisos;
using NoPonto.Application.DTOs.Avisos;

namespace NoPonto.API.Controllers;

// Leitura publica de versao do app e avisos vigentes.
[ApiController]
public sealed class AvisosController(AvisosService avisos, AvisosDispositivoService dispositivos) : ControllerBase
{
    [HttpGet("app/versao")]
    [ProducesResponseType<AppVersaoDto>(200)]
    public async Task<ActionResult<AppVersaoDto>> Versao(CancellationToken ct) =>
        Ok(await avisos.ObterVersaoAsync(ct));

    [HttpGet("avisos")]
    [ProducesResponseType<IReadOnlyList<AvisoDto>>(200)]
    public async Task<ActionResult<IReadOnlyList<AvisoDto>>> Listar(
        [FromQuery] int pagina = 1, [FromQuery] int tamanho = 20, CancellationToken ct = default)
    {
        var ativos = await avisos.ListarAtivosAsync(ct);
        var paginaValida = Math.Max(pagina, 1);
        var tamanhoValido = Math.Clamp(tamanho, 1, 100);
        Response.Headers["X-Total-Count"] = ativos.Count.ToString();
        return Ok(ativos.Skip((paginaValida - 1) * tamanhoValido).Take(tamanhoValido).ToList());
    }

    // Enrollment proprio de avisos: registra o token de push do aparelho.
    [HttpPost("avisos/dispositivo")]
    [ProducesResponseType(204)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> RegistrarDispositivo(
        [FromBody] RegistrarDispositivoRequest request, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(request.InstalacaoId)
            && !Guid.TryParse(request.InstalacaoId.Trim(), out _))
            return BadRequest(new { erro = "instalacao_invalida" });
        var ok = await dispositivos.RegistrarAsync(
            request.Token, request.Plataforma, request.VersaoApp, ct, request.InstalacaoId);
        return ok ? NoContent() : BadRequest(new { erro = "token_invalido" });
    }

    [HttpDelete("avisos/dispositivo")]
    [ProducesResponseType(204)]
    [ProducesResponseType(400)]
    public async Task<IActionResult> RemoverDispositivo(
        [FromBody] RegistrarDispositivoRequest request, CancellationToken ct)
    {
        var ok = await dispositivos.RemoverAsync(request.Token, ct);
        return ok ? NoContent() : BadRequest(new { erro = "token_invalido" });
    }
}
