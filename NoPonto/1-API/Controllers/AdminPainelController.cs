using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Health;

namespace NoPonto.API.Controllers;

// Leituras de operacao para o painel admin: fontes, instalacoes, versoes,
// reportes e linhas do shadow. Protegido pela chave de admin ou pela
// sessao do painel, como as demais rotas em /admin. Fica fora da pasta
// Controllers/Admin, que esta excluida da compilacao no csproj.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin")]
[Produces("application/json")]
public sealed class AdminPainelController(
    FontesHistoricoService historicoFontes) : ControllerBase
{
    /// <summary>Historico em memoria da saude das fontes, amostrado a cada minuto.</summary>
    /// <param name="horas">Janela em horas, de 1 a 48. Padrao 24.</param>
    [HttpGet("fontes/historico")]
    [ProducesResponseType<FontesHistoricoDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public ActionResult<FontesHistoricoDto> FontesHistorico(
        [FromQuery] int horas = 24) => Ok(historicoFontes.Consultar(horas));
}
