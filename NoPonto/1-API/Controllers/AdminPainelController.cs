using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NoPonto.Application.Avisos;
using NoPonto.Application.GPS;
using NoPonto.Application.Health;
using NoPonto.Application.Painel;
using NoPonto.Data.Repositories;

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
    FontesHistoricoService historicoFontes,
    IAvisosPushTokenStore tokens,
    IOptions<AppVersaoOptions> versao,
    TransporteDbContext db,
    EtaShadowRepository etaShadow,
    EtaShadowService etaShadowService,
    TimeProvider clock) : ControllerBase
{
    /// <summary>Historico em memoria da saude das fontes, amostrado a cada minuto.</summary>
    /// <param name="horas">Janela em horas, de 1 a 48. Padrao 24.</param>
    [HttpGet("fontes/historico")]
    [ProducesResponseType<FontesHistoricoDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public ActionResult<FontesHistoricoDto> FontesHistorico(
        [FromQuery] int horas = 24) => Ok(historicoFontes.Consultar(horas));

    /// <summary>Instalacoes com push registrado, so contagens agregadas.</summary>
    [HttpGet("painel/instalacoes")]
    [ProducesResponseType<PainelInstalacoesDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<PainelInstalacoesDto>> Instalacoes(
        CancellationToken ct)
    {
        var registrados = await tokens.ListarAsync(ct);
        return Ok(PainelInstalacoes.Agregar(registrados, clock.GetUtcNow()));
    }

    /// <summary>Versao vigente e distribuicao de versoes nos aparelhos e reportes.</summary>
    [HttpGet("painel/versoes")]
    [ProducesResponseType<PainelVersoesDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<PainelVersoesDto>> Versoes(CancellationToken ct)
    {
        var registrados = await tokens.ListarAsync(ct);
        var porVersaoReportes = await db.Reportes.AsNoTracking()
            .GroupBy(r => r.VersaoApp)
            .Select(g => new { Versao = g.Key, Total = g.Count() })
            .ToListAsync(ct);
        var opcoes = versao.Value;
        return Ok(new PainelVersoesDto(
            clock.GetUtcNow(),
            opcoes.VersaoRecente.Trim(),
            opcoes.VersaoMinimaSuportada.Trim(),
            opcoes.UrlAtualizacao.Trim(),
            PainelInstalacoes.PorChave(registrados.Select(t => t.VersaoApp)),
            // Nulo e vazio contam juntos como "não informado".
            porVersaoReportes
                .GroupBy(r => string.IsNullOrWhiteSpace(r.Versao)
                    ? PainelInstalacoes.NaoInformado : r.Versao.Trim(),
                    StringComparer.OrdinalIgnoreCase)
                .Select(g => new ChaveTotalDto(g.Key, g.Sum(r => r.Total)))
                .OrderByDescending(c => c.Total)
                .ThenBy(c => c.Chave, StringComparer.OrdinalIgnoreCase)
                .ToArray()));
    }

    /// <summary>Estatisticas dos reportes na janela, com serie por dia no horario do Rio.</summary>
    /// <param name="dias">Janela em dias corridos, de 7 a 90. Padrao 30.</param>
    /// <param name="ct">Cancelamento da requisicao.</param>
    [HttpGet("reportes/estatisticas")]
    [ProducesResponseType<ReportesEstatisticasDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<ReportesEstatisticasDto>> ReportesEstatisticas(
        [FromQuery] int dias = 30, CancellationToken ct = default)
    {
        dias = Math.Clamp(dias, 7, 90);
        var agora = clock.GetUtcNow();
        var desde = PainelReportes.DesdeUtc(dias, agora);
        var reportes = await db.Reportes.AsNoTracking()
            .Where(r => r.CriadoEm >= desde)
            .Select(r => new ReporteResumo(
                r.Tipo, r.Estado, r.Plataforma, r.VersaoApp,
                r.CriadoEm, r.RespondidoEm, r.Categoria, r.Diagnostico))
            .ToListAsync(ct);
        return Ok(PainelReportes.Agregar(reportes, dias, agora));
    }

    /// <summary>Linhas com agregado do shadow, para busca no grafico do painel.</summary>
    /// <param name="q">Trecho do codigo da linha, ex.: 838 ou SP8.</param>
    /// <param name="ct">Cancelamento da requisicao.</param>
    [HttpGet("eta-shadow/linhas-disponiveis")]
    [ProducesResponseType<IReadOnlyList<LinhaDisponivelDto>>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<IReadOnlyList<LinhaDisponivelDto>>> LinhasDisponiveis(
        [FromQuery] string? q, CancellationToken ct)
    {
        var celulas = await etaShadow.ListarAsync(ct);
        return Ok(PainelLinhasEta.Agregar(
            celulas, q, etaShadowService.Options.LinhasAmostradas));
    }
}
