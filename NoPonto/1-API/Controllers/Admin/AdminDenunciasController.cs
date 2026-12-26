using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Conta;
using NoPonto.Application.DTOs.Conta;

namespace NoPonto.API.Controllers.Admin;

// Fila de denuncias para a administracao. Protegido pela chave de
// admin, como o resto de /admin. Lista e detalhe mostram o alvo, o
// conteudo denunciado, a reincidencia e o historico de decisoes da
// conta; quem denunciou nao aparece nem aqui.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/denuncias")]
public sealed class AdminDenunciasController(DenunciasConta denuncias)
    : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<DenunciaAdminDto>>(200)]
    [ProducesResponseType(400)]
    public async Task<ActionResult<IReadOnlyList<DenunciaAdminDto>>> Listar(
        [FromQuery] int pagina = 1, [FromQuery] int tamanho = 20,
        [FromQuery] string? status = null,
        [FromQuery] string? tipoAlvo = null,
        [FromQuery] string? busca = null,
        CancellationToken ct = default)
    {
        var statusLimpo = (status ?? "").Trim().ToLowerInvariant();
        if (statusLimpo.Length > 0 &&
            statusLimpo is not ("pendente" or "recusada" or "resolvida"))
            return BadRequest(new
            {
                erros = new[]
                {
                    "status deve ser pendente, recusada ou resolvida.",
                },
            });
        var tipo = (tipoAlvo ?? "").Trim().ToLowerInvariant();
        if (tipo.Length > 0 && tipo is not ("comentario" or "perfil"))
            return BadRequest(new
            {
                erros = new[] { "tipoAlvo deve ser comentario ou perfil." },
            });
        var (itens, total) = await denuncias.ListarAdminAsync(
            pagina, tamanho, status, tipoAlvo, busca, ct);
        Response.Headers["X-Total-Count"] = total.ToString();
        return Ok(itens);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType<DenunciaDetalheAdminDto>(200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<DenunciaDetalheAdminDto>> Detalhe(
        Guid id, CancellationToken ct)
    {
        var detalhe = await denuncias.DetalheAdminAsync(id, ct);
        return detalhe is null ? NaoEncontrada() : Ok(detalhe);
    }

    // Decide a denuncia pendente: recusar, ocultar, obrigar_troca_nome,
    // bloquear_avaliacoes, suspender (duracaoDias, padrao 7) ou
    // banir. Suspender e banir revogam as sessoes da conta na hora.
    [HttpPost("{id:guid}/decidir")]
    [ProducesResponseType<DenunciaDetalheAdminDto>(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(404)]
    [ProducesResponseType(409)]
    public async Task<ActionResult<DenunciaDetalheAdminDto>> Decidir(
        Guid id, [FromBody] DecidirDenunciaRequest pedido,
        CancellationToken ct)
    {
        var resultado = await denuncias.DecidirAdminAsync(id, pedido, ct);
        if (resultado.Detalhe is { } detalhe) return Ok(detalhe);
        if (resultado.Erros is { Count: > 0 })
            return BadRequest(new { erros = resultado.Erros });
        return resultado.Erro switch
        {
            "denuncia_ja_decidida" =>
                Conflict(new { erro = resultado.Erro }),
            _ => NaoEncontrada(),
        };
    }

    private ActionResult NaoEncontrada() =>
        NotFound(new { erro = "denuncia_nao_encontrada" });
}
