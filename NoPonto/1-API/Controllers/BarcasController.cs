using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Barcas;
using NoPonto.Application.GPS;

namespace NoPonto.API.Controllers;

// Barcas são modal de grade: próximas saídas/chegadas programadas e
// objeto estimado no mapa, sempre rotulados como estimativa. Não há
// posição em tempo real pública da operadora.
[ApiController]
[Route("barcas")]
public sealed class BarcasController(BarcasGradeService grade, BarcasVeiculosService veiculos,
    TimeProvider clock) : ControllerBase
{
    /// <summary>
    /// Próximas saídas programadas de uma linha a partir da estação de
    /// origem (codigo da parada, ex. BARCA:praca-xv), com chegada
    /// prevista pela duração média da travessia.
    /// </summary>
    [HttpGet("proximas-saidas")]
    public IActionResult ProximasSaidas([FromQuery] string linha, [FromQuery] string origem,
        [FromQuery] int quantidade = 5)
    {
        var saidas = grade.ProximasSaidas(linha.ToUpperInvariant(), origem,
            clock.GetUtcNow(), quantidade);
        if (saidas.Count == 0)
            return NotFound(new { mensagem = $"Sem grade para a linha {linha} saindo de {origem}." });
        return Ok(new
        {
            linha = saidas[0].CodigoLinha,
            origemParadaCodigo = origem,
            fonte = BarcasGradeService.Fonte,
            estimado = true,
            gradeVersao = grade.Versao,
            gradeVigencia = grade.Vigencia,
            gradeFonte = grade.FonteGrade,
            observacao = grade.Observacao,
            saidas = saidas.Select(x => new
            {
                saidaUtc = x.SaidaUtc,
                chegadaPrevistaUtc = x.ChegadaPrevistaUtc,
                destinoParadaCodigo = x.DestinoParadaCodigo,
                duracaoMinutos = x.DuracaoMinutos,
            }),
        });
    }

    /// <summary>
    /// Barcas estimadas em travessia agora, interpoladas na polilinha
    /// entre saída programada e chegada prevista. Vazio fora do horário
    /// de operação. Filtro opcional por codigo da linha.
    /// </summary>
    [HttpGet("veiculos")]
    public async Task<ActionResult<IReadOnlyList<PosicaoVeiculoDto>>> Veiculos(
        [FromQuery] string? linha, CancellationToken ct)
        => Ok(await veiculos.ListarAsync(clock.GetUtcNow(),
            linha?.ToUpperInvariant(), ct));
}
