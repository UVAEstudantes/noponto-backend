using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.DTOs.Rotas;
using NoPonto.Application.Rotas;

namespace NoPonto.API.Controllers;

// Rota direta de onibus em sombra, so para o painel admin medir a
// qualidade do calculo antes de qualquer tela no app. Protegida pela
// chave de admin ou sessao do painel, como as demais rotas em /admin.
// Fica fora da pasta Controllers/Admin, excluida da compilacao.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/rotas")]
[Produces("application/json")]
[ProducesResponseType(typeof(ProblemDetails), 400)]
[ProducesResponseType(typeof(ProblemDetails), 401)]
[ProducesResponseType(503)]
public sealed class AdminRotasController(
    RotaDiretaService service, BuscaLugaresService buscaLugares) : ControllerBase
{
    /// <summary>
    /// Rota direta de ônibus sem baldeação entre origem e destino.
    /// Paradas próximas por PostGIS dentro de raioCaminhadaMetros
    /// (padrão 800, máximo 2000), só versão atual do padrão e embarque
    /// antes do desembarque na ordem do sentido. Tempos estimados e
    /// rotulados nas etapas: caminhada em linha reta, espera assumida
    /// e viagem pela velocidade típica. Sem rota, rotas vem vazia e
    /// motivoSemRota explica o motivo.
    /// </summary>
    /// <summary>
    /// Autocomplete de origem/destino: POIs e paradas da base, mais
    /// ruas e locais conhecidos do OpenStreetMap na região do Rio.
    /// </summary>
    [HttpGet("lugares"), ProducesResponseType(typeof(LugaresBuscaResposta), 200)]
    public async Task<ActionResult<LugaresBuscaResposta>> Lugares(
        [FromQuery] string? q, CancellationToken ct) =>
        Ok(await buscaLugares.BuscarAsync(q, ct));

    [HttpPost("direta"), ProducesResponseType(typeof(RotasDiretaResposta), 200)]
    public async Task<ActionResult<RotasDiretaResposta>> Direta(
        RotaDiretaRequest? body, CancellationToken ct)
    {
        try { return Ok(await service.CalcularAsync(body, ct)); }
        catch (ArgumentException ex)
        {
            return BadRequest(new ProblemDetails { Status = 400, Title = ex.Message });
        }
    }
}
