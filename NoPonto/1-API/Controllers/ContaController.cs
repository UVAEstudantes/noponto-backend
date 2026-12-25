using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Conta;
using NoPonto.Application.DTOs.Conta;

namespace NoPonto.API.Controllers;

// Conta opcional com nick e senha. Sem e-mail, sem nome real. O app
// continua funcionando sem conta; favoritos e metricas locais nao
// dependem destas rotas.
[ApiController]
[Route("conta")]
public sealed class ContaController(ContaService contas) : ControllerBase
{
    [HttpPost("criar")]
    [ProducesResponseType<SessaoContaDto>(201)]
    [ProducesResponseType(400)]
    [ProducesResponseType(409)]
    [ProducesResponseType(429)]
    public async Task<ActionResult<SessaoContaDto>> Criar(
        [FromBody] CriarContaRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.CriarAsync(pedido, ct);
        if (resultado.Sessao is { } sessao)
            return Created("/conta/eu", sessao);
        return Erro(resultado);
    }

    [HttpPost("entrar")]
    [ProducesResponseType<SessaoContaDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(429)]
    public async Task<ActionResult<SessaoContaDto>> Entrar(
        [FromBody] EntrarContaRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.EntrarAsync(pedido, ct);
        return resultado.Sessao is { } sessao ? Ok(sessao) : Erro(resultado);
    }

    [HttpGet("eu")]
    [ProducesResponseType<MinhaContaDto>(200)]
    [ProducesResponseType(401)]
    public async Task<ActionResult<MinhaContaDto>> Eu(CancellationToken ct)
    {
        var resultado = await contas.MinhaContaAsync(Token(), ct);
        return resultado.Conta is { } conta ? Ok(conta) : Erro(resultado);
    }

    [HttpPost("sair")]
    [ProducesResponseType(204)]
    [ProducesResponseType(401)]
    public async Task<IActionResult> Sair(CancellationToken ct) =>
        await contas.SairAsync(Token(), ct)
            ? NoContent()
            : Unauthorized(new { erro = "sessao_invalida" });

    // Apagar exige a senha atual: celular desbloqueado nao basta.
    [HttpDelete]
    [ProducesResponseType(204)]
    [ProducesResponseType(401)]
    [ProducesResponseType(429)]
    public async Task<IActionResult> Apagar(
        [FromBody] ApagarContaRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.ApagarAsync(Token(), pedido, ct);
        return resultado.Erro is null && resultado.RetryAfterSegundos is null
            ? NoContent()
            : Erro(resultado);
    }

    private string? Token()
    {
        var cabecalho = Request.Headers.Authorization.ToString();
        return cabecalho.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? cabecalho[7..].Trim()
            : null;
    }

    private ActionResult Erro(ResultadoConta resultado)
    {
        if (resultado.RetryAfterSegundos is { } espera)
        {
            Response.Headers.RetryAfter = espera.ToString();
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                erro = resultado.Erro ?? "limite_conta",
                retryAfterSeconds = espera,
            });
        }
        if (resultado.Erros is { Count: > 0 })
            return BadRequest(new { erros = resultado.Erros });
        return resultado.Erro switch
        {
            "nick_em_uso" => Conflict(new { erro = resultado.Erro }),
            "credenciais_invalidas" or "sessao_invalida" or "senha_incorreta" =>
                Unauthorized(new { erro = resultado.Erro }),
            _ => BadRequest(new { erro = resultado.Erro ?? "pedido_invalido" }),
        };
    }
}
