using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using NoPonto.API.Middlewares;
using NoPonto.Application.Radar;

namespace NoPonto.API.Controllers;

[ApiController, Route("radar/programacoes"), RequestSizeLimit(16_384)]
[ServiceFilter(typeof(RadarHttpFilter))]
public sealed class RadarProgramacoesController(RadarProgramacoesService service) : ControllerBase
{
    private string Credential => Request.Headers.Authorization.ToString();

    [HttpGet]
    public async Task<IActionResult> Listar(CancellationToken ct)
        => Ok(await service.ListarAsync(Credential, ct));

    [HttpPost]
    public async Task<IActionResult> Criar(RadarProgramacaoRequest request, CancellationToken ct)
    {
        var p = await service.SalvarAsync(Credential, null, request, ct);
        return CreatedAtAction(nameof(Buscar), new { id = p.Id }, p);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Buscar(Guid id, CancellationToken ct)
        => Ok(await service.BuscarAsync(Credential, id, ct));

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Atualizar(Guid id, RadarProgramacaoRequest request, CancellationToken ct)
        => Ok(await service.SalvarAsync(Credential, id, request, ct));

    // Silencia so a proxima ocorrencia (acao do aviso previo). Corpo opcional.
    [HttpPost("{id:guid}/pular-ocorrencia")]
    public async Task<IActionResult> PularOcorrencia(Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RadarPularOcorrenciaRequest? request,
        CancellationToken ct)
        => Ok(await service.PularOcorrenciaAsync(Credential, id, request, ct));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Remover(Guid id, [FromQuery] long revisaoEsperada, CancellationToken ct)
    {
        await service.RemoverAsync(Credential, id, revisaoEsperada, ct);
        return NoContent();
    }
}
