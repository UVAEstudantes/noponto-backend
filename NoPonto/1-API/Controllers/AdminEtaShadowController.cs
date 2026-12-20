using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.GPS;
using NoPonto.Data.Repositories;

namespace NoPonto.API.Controllers;

// Leitura dos agregados do shadow do ETA. Protegido pela chave de admin,
// como as demais rotas em /admin.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/eta-shadow")]
public sealed class AdminEtaShadowController(EtaShadowService shadow,
    EtaShadowRepository repository) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Listar(CancellationToken ct)
    {
        var celulas = await repository.ListarAsync(ct);
        return Ok(new
        {
            ativo = shadow.Ativo,
            paradoPorTeto = shadow.ParadoPorTeto,
            pendentes = shadow.Pendentes,
            descartesOverflow = shadow.DescartesOverflow,
            orcamentoMb = shadow.Options.OrcamentoMb,
            celulas = celulas.Select(c => new
            {
                c.Metodo, c.CodigoLinha, c.Horizonte, c.TipoDia, c.Faixa,
                c.Capturadas, c.SemPrevisao, c.Fechadas, c.SemDesfecho,
                erroMedioSegundos = c.Fechadas > 0 ? c.SomaErroSegundos / c.Fechadas : (double?)null,
                erroAbsolutoMedioSegundos = c.Fechadas > 0
                    ? c.SomaErroAbsolutoSegundos / c.Fechadas : (double?)null,
                c.Acerto1Min, c.Acerto2Min, c.Acerto5Min, c.DentroIntervaloIncerteza,
                c.SaltosAcima3Min, c.SaltosAcima5Min, c.ComparacoesSalto,
                c.AtualizacoesSemSentido, c.PerdasIdentidade, c.SegundosInvisivel
            })
        });
    }
}
