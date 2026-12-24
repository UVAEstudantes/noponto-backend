using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.DTOs.Reportes;
using NoPonto.Application.Reportes;

namespace NoPonto.API.Controllers;

// Envio publico de reporte de problema pelo app e conversa do usuario
// com a administracao: meus reportes, complemento e "tambem aconteceu".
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

    // Reportes da propria instalacao, mais novos primeiro, com estado,
    // resposta e conversa. Instalacao desconhecida devolve lista vazia.
    [HttpGet("instalacao/{instalacaoId:guid}")]
    [ProducesResponseType<IReadOnlyList<MeuReporteDto>>(200)]
    public async Task<ActionResult<IReadOnlyList<MeuReporteDto>>> MeusReportes(
        Guid instalacaoId, [FromQuery] int limite = 50, CancellationToken ct = default) =>
        Ok(await reportes.ListarDaInstalacaoAsync(instalacaoId, limite, ct));

    // Complemento do dono do reporte; reabre o estado para novo. Reporte
    // de outra instalacao responde 404, como se nao existisse.
    [HttpPost("{id:guid}/complemento")]
    [ProducesResponseType<ComplementoReporteDto>(201)]
    [ProducesResponseType<ComplementoReporteDto>(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(404)]
    [ProducesResponseType(429)]
    public async Task<ActionResult<ComplementoReporteDto>> Complementar(
        Guid id, [FromBody] ComplementoReporteRequest pedido, CancellationToken ct)
    {
        var (complemento, status, espera) = await reportes.ComplementarAsync(id, pedido, ct);
        if (status == "limite_complementos" && espera is { } segundos)
        {
            Response.Headers.RetryAfter = segundos.ToString();
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                status = 429,
                code = status,
                retryAfterSeconds = segundos,
            });
        }
        return status switch
        {
            "ok" => complemento!.Duplicado
                ? Ok(complemento)
                : Created($"/reportes/{id}", complemento),
            "nao_encontrado" => NotFound(new { erro = status }),
            _ => BadRequest(new { erro = status }),
        };
    }

    // "Tambem aconteceu comigo": uma vez por instalacao e reporte, sem
    // expor quem marcou. Devolve so a contagem.
    [HttpPost("{id:guid}/tambem-aconteceu")]
    [ProducesResponseType<TambemAconteceuDto>(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<TambemAconteceuDto>> TambemAconteceu(
        Guid id, [FromBody] TambemAconteceuRequest pedido, CancellationToken ct)
    {
        var (resultado, status) = await reportes.TambemAconteceuAsync(id, pedido, ct);
        return status switch
        {
            "ok" => Ok(resultado),
            "nao_encontrado" => NotFound(new { erro = status }),
            _ => BadRequest(new { erro = status }),
        };
    }
}
