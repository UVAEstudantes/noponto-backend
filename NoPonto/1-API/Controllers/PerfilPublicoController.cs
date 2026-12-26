using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Conta;
using NoPonto.Application.DTOs.Conta;

namespace NoPonto.API.Controllers;

// Perfil publico pelo nome de exibicao. So aparece quem ligou o
// perfil publico e definiu nomePerfil; perfil privado, conta
// suspensa ou banida e nome inexistente respondem o mesmo 404, sem
// login, sem id da conta e sem data exata de cadastro.
[ApiController]
public sealed class PerfilPublicoController(ContaService contas)
    : ControllerBase
{
    [HttpGet("perfis/{nomeExibicao}")]
    [ProducesResponseType<PerfilPublicoDto>(200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<PerfilPublicoDto>> Perfil(
        string nomeExibicao, CancellationToken ct)
    {
        var resultado = await contas.PerfilPublicoAsync(nomeExibicao, ct);
        return resultado.PerfilPublico is { } perfil
            ? Ok(perfil)
            : NotFound(new { erro = "perfil_nao_encontrado" });
    }
}
