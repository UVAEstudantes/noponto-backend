using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Rotas;

namespace NoPonto.API.Controllers;

// Rotas multimodais no painel admin, para medir a qualidade do
// calculo. Protegida pela chave de admin ou sessao do painel, como
// as demais rotas em /admin. Fica fora da pasta Controllers/Admin,
// excluida da compilacao. As acoes vivem em RotasControllerBase,
// compartilhadas com o endpoint publico do app (/rotas).
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/rotas")]
[Produces("application/json")]
[ProducesResponseType(typeof(ProblemDetails), 400)]
[ProducesResponseType(typeof(ProblemDetails), 401)]
[ProducesResponseType(503)]
public sealed class AdminRotasController(
    RotaDiretaService service, BuscaLugaresService buscaLugares)
    : RotasControllerBase(service, buscaLugares);
