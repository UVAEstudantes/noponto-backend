using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Conta;
using NoPonto.Application.DTOs.Conta;

namespace NoPonto.API.Controllers.Admin;

// Moderacao das avaliacoes. Protegido pela chave de admin, como o
// resto de /admin. A lista mostra nome de exibicao e id curto da
// conta, sem login.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/avaliacoes")]
public sealed class AdminAvaliacoesController(AvaliacoesConta avaliacoes)
    : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<AvaliacaoAdminDto>>(200)]
    public async Task<ActionResult<IReadOnlyList<AvaliacaoAdminDto>>> Listar(
        [FromQuery] int pagina = 1, [FromQuery] int tamanho = 20,
        [FromQuery] string? tipoAlvo = null,
        [FromQuery] string? alvoId = null,
        [FromQuery] bool? oculta = null,
        [FromQuery] string? busca = null,
        CancellationToken ct = default)
    {
        var (itens, total) = await avaliacoes.ListarAdminAsync(
            pagina, tamanho, tipoAlvo, alvoId, oculta, busca, ct);
        Response.Headers["X-Total-Count"] = total.ToString();
        return Ok(itens);
    }

    [HttpPost("{id:guid}/ocultar")]
    [ProducesResponseType<AvaliacaoAdminDto>(200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<AvaliacaoAdminDto>> Ocultar(
        Guid id, CancellationToken ct)
    {
        var avaliacao = await avaliacoes.OcultarAdminAsync(id, true, ct);
        return avaliacao is null ? NaoEncontrada() : Ok(avaliacao);
    }

    [HttpPost("{id:guid}/restaurar")]
    [ProducesResponseType<AvaliacaoAdminDto>(200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<AvaliacaoAdminDto>> Restaurar(
        Guid id, CancellationToken ct)
    {
        var avaliacao = await avaliacoes.OcultarAdminAsync(id, false, ct);
        return avaliacao is null ? NaoEncontrada() : Ok(avaliacao);
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(204)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Apagar(Guid id, CancellationToken ct) =>
        await avaliacoes.ApagarAdminAsync(id, ct)
            ? NoContent()
            : NaoEncontrada();

    // Bloqueia a conta autora de criar ou editar avaliacoes. As que
    // ela ja fez continuam visiveis ate serem ocultadas ou apagadas.
    [HttpPost("{id:guid}/bloquear-conta")]
    [ProducesResponseType<BloqueioAvaliacoesDto>(200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<BloqueioAvaliacoesDto>> BloquearConta(
        Guid id, CancellationToken ct)
    {
        var bloqueio = await avaliacoes.BloquearAdminAsync(id, true, ct);
        return bloqueio is null ? NaoEncontrada() : Ok(bloqueio);
    }

    [HttpPost("{id:guid}/desbloquear-conta")]
    [ProducesResponseType<BloqueioAvaliacoesDto>(200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<BloqueioAvaliacoesDto>> DesbloquearConta(
        Guid id, CancellationToken ct)
    {
        var bloqueio = await avaliacoes.BloquearAdminAsync(id, false, ct);
        return bloqueio is null ? NaoEncontrada() : Ok(bloqueio);
    }

    private ActionResult NaoEncontrada() =>
        NotFound(new { erro = "avaliacao_nao_encontrada" });
}
