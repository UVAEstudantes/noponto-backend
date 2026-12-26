using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Conta;
using NoPonto.Application.DTOs.Conta;

namespace NoPonto.API.Controllers;

// Avaliacoes de linha e de parada/estacao. O resumo e publico e so
// mostra nome de exibicao; avaliar exige conta com nome de exibicao.
[ApiController]
public sealed class AvaliacoesController(AvaliacoesConta avaliacoes)
    : ControllerBase
{
    // Resumo do alvo com avaliacoes paginadas, com ou sem comentario. pagina e
    // 1-based (padrao 1) e tamanho tem padrao 10 e teto 50; valor fora da faixa
    // e ajustado para a faixa, nao recusado. ordenacao aceita recentes
    // (padrao), antigas, nota_maior e nota_menor; nota filtra as avaliacoes
    // de 1 a 5 sem mexer no agregado. A resposta traz total ja filtrado,
    // pagina e tamanho efetivos e temMais, alem dos campos do resumo.
    [HttpGet("avaliacoes")]
    [ProducesResponseType<ResumoAvaliacoesDto>(200)]
    [ProducesResponseType(400)]
    public async Task<ActionResult<ResumoAvaliacoesDto>> Resumo(
        [FromQuery] string? tipoAlvo, [FromQuery] string? alvoId,
        [FromQuery] int pagina = 1,
        [FromQuery] int tamanho = AvaliacoesConta.TamanhoPadraoPagina,
        [FromQuery] string? ordenacao = null,
        [FromQuery] int? nota = null,
        CancellationToken ct = default)
    {
        var resultado = await avaliacoes.ResumoAsync(
            tipoAlvo, alvoId, pagina, tamanho, ordenacao, nota, ct);
        return resultado.Resumo is { } resumo ? Ok(resumo) : Erro(resultado);
    }

    [HttpGet("conta/avaliacoes/minha")]
    [ProducesResponseType<MinhaAvaliacaoDto>(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<MinhaAvaliacaoDto>> Minha(
        [FromQuery] string? tipoAlvo, [FromQuery] string? alvoId,
        CancellationToken ct)
    {
        var resultado = await avaliacoes.MinhaAsync(
            Token(), tipoAlvo, alvoId, ct);
        return resultado.Avaliacao is { } avaliacao
            ? Ok(avaliacao)
            : Erro(resultado);
    }

    // Criar e editar a propria avaliacao do alvo. 201 quando nasce,
    // 200 quando edita a que ja existia.
    [HttpPut("conta/avaliacoes")]
    [ProducesResponseType<MinhaAvaliacaoDto>(200)]
    [ProducesResponseType<MinhaAvaliacaoDto>(201)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(403)]
    [ProducesResponseType(429)]
    public async Task<ActionResult<MinhaAvaliacaoDto>> Salvar(
        [FromBody] SalvarAvaliacaoRequest pedido, CancellationToken ct)
    {
        var resultado = await avaliacoes.SalvarAsync(Token(), pedido, ct);
        if (resultado.Avaliacao is not { } avaliacao) return Erro(resultado);
        return resultado.Criada
            ? Created(
                $"/avaliacoes?tipoAlvo={avaliacao.TipoAlvo}" +
                $"&alvoId={Uri.EscapeDataString(avaliacao.AlvoId)}",
                avaliacao)
            : Ok(avaliacao);
    }

    [HttpDelete("conta/avaliacoes")]
    [ProducesResponseType(204)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(404)]
    public async Task<IActionResult> Apagar(
        [FromQuery] string? tipoAlvo, [FromQuery] string? alvoId,
        CancellationToken ct)
    {
        var resultado = await avaliacoes.ApagarAsync(
            Token(), tipoAlvo, alvoId, ct);
        return resultado.Erro is null && resultado.Erros is null
            ? NoContent()
            : Erro(resultado);
    }

    private string? Token()
    {
        var cabecalho = Request.Headers.Authorization.ToString();
        return cabecalho.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? cabecalho[7..].Trim()
            : null;
    }

    private ActionResult Erro(ResultadoAvaliacao resultado)
    {
        if (resultado.RetryAfterSegundos is { } espera)
        {
            Response.Headers.RetryAfter = espera.ToString();
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                erro = resultado.Erro ?? "limite_conta",
                retryAfterSeconds = espera,
            });
        }
        if (resultado.Erros is { Count: > 0 })
            return BadRequest(new { erros = resultado.Erros });
        return resultado.Erro switch
        {
            "sessao_invalida" => Unauthorized(new { erro = resultado.Erro }),
            "nome_exibicao_necessario" or "avaliacoes_bloqueadas"
                or "troca_nome_necessaria" =>
                StatusCode(StatusCodes.Status403Forbidden,
                    new { erro = resultado.Erro }),
            "avaliacao_nao_encontrada" =>
                NotFound(new { erro = resultado.Erro }),
            _ => BadRequest(new { erro = resultado.Erro ?? "pedido_invalido" }),
        };
    }
}
