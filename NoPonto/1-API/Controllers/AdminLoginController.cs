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
    LimiteLoginAdmin limite,
    ILogger<AdminLoginController> logger) : ControllerBase
{
    /// <summary>Entra no painel com a senha de admin e recebe o cookie de sessao.</summary>
    [HttpPost("login")]
    [ProducesResponseType<SessaoDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(429)]
    [ProducesResponseType(503)]
    public ActionResult<SessaoDto> Login([FromBody] LoginDto pedido)
    {
        if (!sessao.Configurado)
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { status = 503, title = "Login do painel nao configurado no servidor." });
        // RemoteIpAddress ja e o IP real atras do tunel quando
        // Seguranca:CONFIAR_PROXY esta ligado; sem confiar no proxy, e o IP
        // da conexao. Nao ler X-Forwarded-For aqui: header cru e forjavel.
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "desconhecido";
        var agora = DateTimeOffset.UtcNow;
        if (limite.Bloqueado(ip, agora, out var espera))
            return Bloqueado(espera);
        if (!sessao.SenhaConfere(pedido.Senha))
        {
            logger.LogWarning("Falha de login do painel admin de {ip}", ip);
            if (limite.RegistrarFalha(ip, agora) is { } bloqueio)
            {
                logger.LogWarning(
                    "Login do painel admin bloqueado para {ip} por {minutos} minutos apos tentativas falhas",
                    ip, (int)bloqueio.TotalMinutes);
                return Bloqueado(bloqueio);
            }
            return Unauthorized(new { status = 401, title = "Senha incorreta." });
        }
        limite.RegistrarSucesso(ip);
        Response.Cookies.Append(SessaoAdmin.NomeCookie, sessao.EmitirToken(agora),
            sessao.OpcoesCookie(Request.IsHttps));
        logger.LogInformation("Login do painel admin de {ip}", ip);
        return Ok(new SessaoDto(true, agora.Add(sessao.Duracao)));
    }

    // 429 igual para qualquer senha durante o bloqueio, certa ou errada:
    // a resposta nao diz nada sobre a senha enviada.
    private ActionResult<SessaoDto> Bloqueado(TimeSpan espera)
    {
        var segundos = Math.Max(1, (int)Math.Ceiling(espera.TotalSeconds));
        Response.Headers.RetryAfter = segundos.ToString();
        var minutos = Math.Max(1, (int)Math.Ceiling(espera.TotalMinutes));
        return StatusCode(StatusCodes.Status429TooManyRequests, new
        {
            status = 429,
            code = "login_bloqueado",
            title = $"Muitas tentativas de login. Tente novamente em {minutos} {(minutos == 1 ? "minuto" : "minutos")}.",
            retryAfterSeconds = segundos,
        });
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
