using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.TremSchedule;

namespace NoPonto.API.Controllers;

// Grade programada do trem, equivalente a das barcas: saidas do dia de
// servico da estacao no sentido selecionado, a partir da RailSchedule
// ativa da linha. Horario programado, nunca tempo real.
[ApiController]
[Route("trem")]
public sealed class TremController(ITremGradeService grade,
    TimeProvider clock) : ControllerBase
{
    /// <summary>
    /// Grade completa do dia de servico de uma linha saindo da estacao
    /// (codigo da parada); sem operacao hoje, o proximo dia com grade.
    /// Linha pelo codigo (ex. TREM-SANTA-CRUZ) ou pelo nome. Estacao
    /// intermediaria com saidas nos dois sentidos pede padraoVersaoId
    /// do percurso selecionado (ou sentidoId) para resolver o sentido. Sem grade
    /// publicada para a linha, 404.
    /// </summary>
    [HttpGet("grade")]
    public async Task<IActionResult> Grade([FromQuery] string linha,
        [FromQuery] string origem, [FromQuery] Guid? padraoVersaoId,
        [FromQuery] Guid? sentidoId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(linha)
            || string.IsNullOrWhiteSpace(origem))
            return BadRequest(new
            {
                mensagem = "Informe linha e origem para consultar a grade.",
            });
        var resultado = await grade.GradeAsync(linha, origem, padraoVersaoId,
            sentidoId, clock.GetUtcNow(), ct);
        if (resultado.Status == TremGradeStatus.Ambiguo)
            return BadRequest(new { mensagem = resultado.Mensagem });
        if (resultado.Grade is not { } gradeDia)
            return NotFound(new { mensagem = resultado.Mensagem });
        return Ok(new
        {
            linha = gradeDia.CodigoLinha,
            linhaNome = gradeDia.NomeLinha,
            origemParadaCodigo = gradeDia.OrigemParadaCodigo,
            destinoParadaCodigo = gradeDia.DestinoParadaCodigo,
            destinosParadaCodigos = gradeDia.DestinosParadaCodigos,
            dataLocal = gradeDia.DataLocal.ToString("yyyy-MM-dd"),
            tipoDia = gradeDia.TipoDia,
            duracaoMinutos = gradeDia.DuracaoMinutos,
            duracaoMinimaMinutos = gradeDia.DuracaoMinimaMinutos,
            duracaoMaximaMinutos = gradeDia.DuracaoMaximaMinutos,
            fonte = TremGradeService.Fonte,
            estimado = true,
            gradeVersaoId = gradeDia.GradeVersaoId,
            gradeFonte = gradeDia.GradeFonte,
            gradeImportadaEmUtc = gradeDia.GradeImportadaEmUtc,
            observacao = TremGradeService.Observacao,
            saidasUtc = gradeDia.Saidas.Select(x => x.SaidaUtc),
            saidas = gradeDia.Saidas.Select(x => new
            {
                saidaUtc = x.SaidaUtc,
                chegadaPrevistaUtc = x.ChegadaPrevistaUtc,
                destinoParadaCodigo = x.DestinoParadaCodigo,
                duracaoMinutos = x.DuracaoMinutos,
                padraoVersaoId = x.PadraoVersaoId,
            }),
        });
    }
}
