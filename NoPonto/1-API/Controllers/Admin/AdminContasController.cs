using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Conta;
using NoPonto.Application.DTOs.Conta;

namespace NoPonto.API.Controllers.Admin;

// Lista de contas para a administracao. Protegido pela chave de
// admin, como o resto de /admin. So nome de exibicao, datas,
// contagens e bloqueio: nunca login nem dado sensivel.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/contas")]
public sealed class AdminContasController(ContaService contas)
    : ControllerBase
{
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<ContaAdminDto>>(200)]
    [ProducesResponseType(400)]
    public async Task<ActionResult<IReadOnlyList<ContaAdminDto>>> Listar(
        [FromQuery] int pagina = 1, [FromQuery] int tamanho = 20,
        [FromQuery] string? busca = null,
        [FromQuery] string? ordenacao = "-criadaEm",
        CancellationToken ct = default)
    {
        if (!ContaService.OrdenacaoContasValida(ordenacao))
            return BadRequest(new
            {
                erros = new[]
                {
                    "ordenacao deve ser -criadaEm, criadaEm, " +
                    "-nomeExibicao, nomeExibicao, -ultimoAcessoEm " +
                    "ou ultimoAcessoEm.",
                },
            });
        var (itens, total) = await contas.ListarContasAdminAsync(
            pagina, tamanho, busca, ordenacao, ct);
        Response.Headers["X-Total-Count"] = total.ToString();
        return Ok(itens);
    }
}
