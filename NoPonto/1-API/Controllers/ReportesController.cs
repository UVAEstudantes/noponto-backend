using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.DTOs.Reportes;
using NoPonto.Application.Reportes;

namespace NoPonto.API.Controllers;

// Envio publico de reporte de problema pelo app.
[ApiController]
[Route("reportes")]
public sealed class ReportesController(ReportesService reportes) : ControllerBase
{
    // 201 reporte novo; 200 duplicado de retry (sucesso, sem novo disparo
    // de notificacao); 429 limite temporario com Retry-After e code
    // limite_reportes, para a fila do app agendar nova tentativa em vez
    // de descartar ou retentar sem parar; 400 validacao definitiva.
    [HttpPost]
    [ProducesResponseType<ReporteCriadoDto>(201)]
    [ProducesResponseType<ReporteCriadoDto>(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(429)]
    public async Task<ActionResult<ReporteCriadoDto>> Criar(
        [FromBody] CriarReporteRequest pedido, CancellationToken ct)
    {
        var resultado = await reportes.CriarAsync(pedido, ct);
        if (resultado.RetryAfterSegundos is { } espera)
        {
            Response.Headers.RetryAfter = espera.ToString();
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                status = 429,
                code = resultado.CodigoLimite ?? "limite_reportes",
                retryAfterSeconds = espera,
                erros = resultado.Erros,
            });
        }
        if (resultado.Criado is null)
            return BadRequest(new { erros = resultado.Erros });
        return resultado.Criado.Duplicado
            ? Ok(resultado.Criado)
            : Created($"/admin/reportes/{resultado.Criado.Id}", resultado.Criado);
    }
}
