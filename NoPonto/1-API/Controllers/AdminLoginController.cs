using Microsoft.AspNetCore.Mvc;
using NoPonto.API.Seguranca;

namespace NoPonto.API.Controllers;

// Login do painel admin. A senha e conferida contra o hash do ambiente e a
// sessao volta em cookie httpOnly; a chave de admin nao passa pelo navegador.
// Fica fora da pasta Controllers/Admin, excluida da compilacao no csproj.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin")]
[Produces("application/json")]
public sealed class AdminLoginController(SessaoAdmin sessao,
    ILogger<AdminLoginController> logger) : ControllerBase
{
    /// <summary>Entra no painel com a senha de admin e recebe o cookie de sessao.</summary>
    [HttpPost("login")]
    [ProducesResponseType<SessaoDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public ActionResult<SessaoDto> Login([FromBody] LoginDto pedido)
    {
        if (!sessao.Configurado)
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { status = 503, title = "Login do painel nao configurado no servidor." });
        if (!sessao.SenhaConfere(pedido.Senha))
        {
            logger.LogWarning("Falha de login do painel admin de {ip}",
                HttpContext.Connection.RemoteIpAddress);
            return Unauthorized(new { status = 401, title = "Senha incorreta." });
        }
        var agora = DateTimeOffset.UtcNow;
        Response.Cookies.Append(SessaoAdmin.NomeCookie, sessao.EmitirToken(agora),
            sessao.OpcoesCookie(Request.IsHttps));
        logger.LogInformation("Login do painel admin de {ip}",
            HttpContext.Connection.RemoteIpAddress);
        return Ok(new SessaoDto(true, agora.Add(sessao.Duracao)));
    }

    /// <summary>Sai do painel apagando o cookie de sessao.</summary>
    [HttpPost("logout")]
    [ProducesResponseType<SessaoDto>(200)]
    public ActionResult<SessaoDto> Logout()
    {
        Response.Cookies.Delete(SessaoAdmin.NomeCookie,
            sessao.OpcoesCookie(Request.IsHttps));
        return Ok(new SessaoDto(false, null));
    }

    /// <summary>Estado da sessao atual, para o painel decidir a tela inicial.</summary>
    [HttpGet("sessao")]
    [ProducesResponseType<SessaoDto>(200)]
    [ProducesResponseType(401)]
    public ActionResult<SessaoDto> Sessao() => Ok(new SessaoDto(true, null));
}

public sealed record LoginDto(string? Senha);

public sealed record SessaoDto(bool Autenticado, DateTimeOffset? ExpiraEm);
