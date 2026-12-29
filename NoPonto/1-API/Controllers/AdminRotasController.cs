using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.DTOs.Rotas;
using NoPonto.Application.Rotas;

namespace NoPonto.API.Controllers;

// Rotas de onibus em sombra, so para o painel admin medir a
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
    /// Autocomplete de origem/destino: POIs e paradas da base, mais
    /// ruas, endereços e locais conhecidos do OpenStreetMap na
    /// região do Rio, ordenados pela relevância. Sigla conhecida
    /// expande (UVA acha a Universidade Veiga de Almeida) e endereço
    /// com número é buscado como endereço.
    /// </summary>
    [HttpGet("lugares"), ProducesResponseType(typeof(LugaresBuscaResposta), 200)]
    public async Task<ActionResult<LugaresBuscaResposta>> Lugares(
        [FromQuery] string? q, CancellationToken ct) =>
        Ok(await buscaLugares.BuscarAsync(q, ct));

    /// <summary>
    /// Rotas de ônibus entre origem e destino: diretas e com uma
    /// baldeação (mesma parada ou caminhada curta entre paradas
    /// próximas), misturadas e ordenadas pelo tempo total estimado,
    /// no máximo cinco. Paradas próximas por PostGIS dentro de
    /// raioCaminhadaMetros (padrão 800, máximo 2000), só versão atual
    /// do padrão e embarque antes do desembarque na ordem do sentido
    /// em cada perna. Tempos estimados e rotulados nas etapas:
    /// caminhada em linha reta, espera assumida por embarque,
    /// penalidade de troca e viagem pela velocidade típica. Cada
    /// rota traz tipo (direta/baldeacao), pernas com geometria
    /// recortada e paradas, e a troca quando houver. Sem rota, rotas
    /// vem vazia e motivoSemRota explica o motivo.
    /// </summary>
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
