using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Conta;
using NoPonto.Application.DTOs.Conta;

namespace NoPonto.API.Controllers;

// Denuncia de comentario ou de perfil, com conta logada. Quem
// denuncia nunca aparece para a pessoa denunciada nem para a
// administracao. Repetir a denuncia do mesmo alvo enquanto a
// primeira esta pendente devolve a mesma linha (200), sem criar
// outra e sem consumir o limite de abuso.
[ApiController]
[Route("denuncias")]
public sealed class DenunciasController(DenunciasConta denuncias)
    : ControllerBase
{
    // Motivos fechados de cada tipo, para o app montar a lista sem
    // decorar codigo.
    [HttpGet("motivos")]
    [ProducesResponseType<MotivosDenunciaDto>(200)]
    public ActionResult<MotivosDenunciaDto> Motivos() => Ok(
        new MotivosDenunciaDto(
            DenunciasConta.MotivosComentario,
            DenunciasConta.MotivosPerfil));

    [HttpPost]
    [ProducesResponseType<DenunciaCriadaDto>(201)]
    [ProducesResponseType<DenunciaCriadaDto>(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(404)]
    [ProducesResponseType(429)]
    public async Task<ActionResult<DenunciaCriadaDto>> Criar(
        [FromBody] CriarDenunciaRequest pedido, CancellationToken ct)
    {
        var resultado = await denuncias.CriarAsync(Token(), pedido, ct);
        if (resultado.Denuncia is { } denuncia)
            return resultado.Criada
                ? StatusCode(StatusCodes.Status201Created, denuncia)
                : Ok(denuncia);
        if (resultado.RetryAfterSegundos is { } espera)
        {
            Response.Headers.RetryAfter = espera.ToString();
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                erro = resultado.Erro ?? "limite_denuncias",
                retryAfterSeconds = espera,
            });
        }
        if (resultado.Erros is { Count: > 0 })
            return BadRequest(new { erros = resultado.Erros });
        return resultado.Erro switch
        {
            "sessao_invalida" => Unauthorized(new { erro = resultado.Erro }),
            "alvo_nao_encontrado" => NotFound(new { erro = resultado.Erro }),
            "denuncia_propria" => BadRequest(new
            {
                erro = resultado.Erro,
                mensagem = "Voce nao pode denunciar o proprio " +
                           "perfil ou a propria avaliacao.",
            }),
            _ => BadRequest(new { erro = resultado.Erro ?? "pedido_invalido" }),
        };
    }

    private string? Token()
    {
        var cabecalho = Request.Headers.Authorization.ToString();
        return cabecalho.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? cabecalho[7..].Trim()
            : null;
    }
}
