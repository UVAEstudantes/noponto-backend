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

    // Silencia so a ocorrencia informada (acao do aviso previo).
    // ocorrenciaUtc e obrigatoria: sem ela, 400 ocorrencia_obrigatoria.
    [HttpPost("{id:guid}/pular-ocorrencia")]
    public async Task<IActionResult> PularOcorrencia(Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RadarPularOcorrenciaRequest? request,
        CancellationToken ct)
        => Ok(await service.PularOcorrenciaAsync(Credential, id, request, ct));

    // Silenciar com o processo morto: o receiver nativo nao tem a
    // credencial, entao autentica pelo token assinado de escopo unico que
    // veio nos dados do aviso previo. Mesmo gate/rate limit do controller.
    [HttpPost("{id:guid}/pular-ocorrencia-assinado")]
    public async Task<IActionResult> PularOcorrenciaAssinado(Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RadarPularOcorrenciaAssinadoRequest? request,
        CancellationToken ct)
        => Ok(await service.PularOcorrenciaAssinadoAsync(id, request, ct));

    // Antecipa a ocorrencia do aviso previo: sessao comeca agora e vai
    // ate o fim normal (inicio programado + 1h). Corpo opcional.
    [HttpPost("{id:guid}/antecipar-ocorrencia")]
    public async Task<IActionResult> AnteciparOcorrencia(Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RadarAnteciparOcorrenciaRequest? request,
        CancellationToken ct)
        => Ok(await service.AnteciparOcorrenciaAsync(Credential, id, request, ct));

    // Antecipar com o processo morto: token assinado proprio da acao
    // antecipar, vindo nos dados do aviso previo. Mesmo gate/rate limit.
    [HttpPost("{id:guid}/antecipar-ocorrencia-assinado")]
    public async Task<IActionResult> AnteciparOcorrenciaAssinado(Guid id,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RadarAnteciparOcorrenciaAssinadoRequest? request,
        CancellationToken ct)
        => Ok(await service.AnteciparOcorrenciaAssinadoAsync(id, request, ct));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Remover(Guid id, [FromQuery] long revisaoEsperada, CancellationToken ct)
    {
        await service.RemoverAsync(Credential, id, revisaoEsperada, ct);
        return NoContent();
    }
}
