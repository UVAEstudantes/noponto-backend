using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Clima;
using NoPonto.Application.DTOs.Clima;

namespace NoPonto.API.Controllers;

// Leitura publica do clima para o app (rotinas e alertas de
// chuva/sol no destino ou no caminho). Sem chave: quem chama a
// fonte externa e o backend, com cache por regiao e hora e teto
// proprio de requisicoes por IP.
[ApiController]
[Route("clima")]
[Produces("application/json")]
public sealed class ClimaController(ClimaService service) : ControllerBase
{
    /// <summary>
    /// Clima atual e das proximas 12 horas no ponto pedido
    /// (regiao metropolitana do Rio e Costa Verde): temperatura,
    /// sensacao, chuva, probabilidade de chuva, UV e vento, com
    /// resumo das proximas 6 horas. Fonte fora sem cache responde
    /// 200 com disponivel=false.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(ClimaResposta), 200)]
    [ProducesResponseType(400)]
    public async Task<ActionResult<ClimaResposta>> Obter(
        [FromQuery] double? latitude, [FromQuery] double? longitude,
        CancellationToken ct)
    {
        if (latitude is null || longitude is null
            || !double.IsFinite(latitude.Value)
            || !double.IsFinite(longitude.Value))
            return BadRequest(new { erro = "coordenada_invalida" });
        if (!ClimaService.DentroDaArea(latitude.Value, longitude.Value))
            return BadRequest(new { erro = "coordenada_fora_da_area" });
        // Cache curto no aparelho: a regiao so muda na virada da
        // hora, 5 minutos nao escondem alerta novo.
        Response.Headers.CacheControl = "public, max-age=300";
        return Ok(await service.ObterAsync(
            latitude.Value, longitude.Value, ct));
    }
}
