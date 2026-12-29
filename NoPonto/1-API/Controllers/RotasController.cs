using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Rotas;

namespace NoPonto.API.Controllers;

// Rotas multimodais para o app, sem chave: mesmo contrato e mesmo
// calculo do painel admin (/admin/rotas), via RotasControllerBase.
// A protecao aqui e o limite proprio por IP em LimiteRequisicoes
// (calculo e busca de lugares separados, abaixo do limite publico
// geral), alem da validacao do servico, que ja limita raio, limite
// de rotas, baldeacoes e linhas pedidas.
[ApiController]
[Route("rotas")]
[Produces("application/json")]
[ProducesResponseType(typeof(ProblemDetails), 400)]
[ProducesResponseType(typeof(ProblemDetails), 429)]
public sealed class RotasController(
    RotaDiretaService service, BuscaLugaresService buscaLugares)
    : RotasControllerBase(service, buscaLugares);
