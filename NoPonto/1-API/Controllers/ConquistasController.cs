using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Conta;
using NoPonto.Application.DTOs.Conta;

namespace NoPonto.API.Controllers;

// Raridade das conquistas do catalogo: percentual das contas
// ativas que desbloquearam cada uma. So agregado, sem conta, sem
// login e sem total de contas; abaixo da amostra minima o status
// e ainda_medindo e nenhum percentual sai.
[ApiController]
public sealed class ConquistasController(ContaService contas)
    : ControllerBase
{
    [HttpGet("conquistas/raridade")]
    [ProducesResponseType<RaridadesConquistasDto>(200)]
    public async Task<ActionResult<RaridadesConquistasDto>> Raridade(
        CancellationToken ct)
    {
        var resultado = await contas.RaridadesConquistasAsync(ct);
        return Ok(resultado.Raridades);
    }
}
