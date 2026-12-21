using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.DTOs.Compartilhado;
using NoPonto.Application.DTOs.Tarifas;
using NoPonto.Application.Tarifas;
using NoPonto.Domain.Tarifas;

namespace NoPonto.API.Controllers;

// Fachada de tarifas e pagamentos para o painel admin, que so alcanca
// rotas em /admin pelo proxy. Leitura agregada numa foto so e escrita
// espelhando os endpoints publicos, chamando o mesmo TarifaService e as
// mesmas validacoes. Protegida pela chave de admin ou sessao do painel,
// como as demais rotas em /admin. Fica fora da pasta Controllers/Admin,
// que esta excluida da compilacao no csproj.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/tarifas")]
[Produces("application/json")]
[TarifasErrorFilter]
[ProducesResponseType(typeof(ProblemDetails), 400)]
[ProducesResponseType(typeof(ProblemDetails), 401)]
[ProducesResponseType(typeof(ProblemDetails), 404)]
[ProducesResponseType(typeof(ProblemDetails), 409)]
[ProducesResponseType(503)]
public sealed class AdminTarifasController(TarifaService service) : ControllerBase
{
    /// <summary>Agregado leve: modais com tarifa e formas, catalogo de formas e total de excecoes. Linhas com excecao ou vinculo proprio vem de /excecoes paginado.</summary>
    [HttpGet, ProducesResponseType(typeof(TarifasAdminResposta), 200)]
    public async Task<ActionResult<TarifasAdminResposta>> Listar(CancellationToken ct) =>
        Ok(await service.ListarAdminAsync(ct));

    /// <summary>Busca linhas por trecho do codigo ou do nome, no maximo 20, para nova excecao.</summary>
    [HttpGet("linhas"), ProducesResponseType(typeof(IReadOnlyList<LinhaBuscaAdminResposta>), 200)]
    public async Task<ActionResult<IReadOnlyList<LinhaBuscaAdminResposta>>> BuscarLinhas(
        [FromQuery] string? busca, CancellationToken ct) =>
        Ok(await service.BuscarLinhasAdminAsync(busca, ct));

    /// <summary>
    /// Linhas com excecao de tarifa ou vinculo proprio de formas,
    /// paginadas, com as formas vinculadas de cada linha da pagina.
    /// Valor/fonte nulos: linha so com formas, herdando o modal. Filtros:
    /// busca (codigo ou nome da linha, sem acento), modalId e fonte
    /// (MANUAL ou ARCGIS_SPPO; casa so quem tem excecao daquela fonte).
    /// Ordenacao declarativa, "-" e decrescente: atualizadoEmUtc, codigo,
    /// valor, nome. Padrao "-atualizadoEmUtc,codigo", pageSize de 1 a 100.
    /// </summary>
    [HttpGet("excecoes")]
    [ProducesResponseType(typeof(PaginacaoRespostaDTO<ExcecaoTarifaAdminResposta>), 200)]
    public async Task<ActionResult<PaginacaoRespostaDTO<ExcecaoTarifaAdminResposta>>> ListarExcecoes(
        [FromQuery] string? busca, [FromQuery] Guid? modalId, [FromQuery] string? fonte,
        [FromQuery] int? page, [FromQuery] int? pageSize, [FromQuery] string? ordenar,
        CancellationToken ct) =>
        Ok(await service.ListarExcecoesAdminAsync(busca, modalId, fonte, page, pageSize, ordenar, ct));

    /// <summary>Catalogo de icones Lucide aceitos nas formas de pagamento.</summary>
    [HttpGet("icones"), ProducesResponseType(typeof(IconesTarifaAdminResposta), 200)]
    public ActionResult<IconesTarifaAdminResposta> ListarIcones() =>
        Ok(new IconesTarifaAdminResposta(RegrasTarifarias.IconesDisponiveis));

    /// <summary>Define tarifa padrao MANUAL do modal; repetir o mesmo valor nao altera timestamps.</summary>
    [HttpPut("modais/{modalId:guid}"), ProducesResponseType(204)]
    public async Task<IActionResult> DefinirModal(Guid modalId, TarifaValorRequest body, CancellationToken ct)
    { await service.DefinirAsync(modalId, null, body.Valor, ct); return NoContent(); }

    /// <summary>Remove somente a tarifa padrao do modal. Repeticao e idempotente.</summary>
    [HttpDelete("modais/{modalId:guid}"), ProducesResponseType(204)]
    public async Task<IActionResult> RemoverModal(Guid modalId, CancellationToken ct)
    { await service.RemoverAsync(modalId, null, ct); return NoContent(); }

    /// <summary>Define tarifa especifica MANUAL da linha, com prioridade sobre o modal.</summary>
    [HttpPut("linhas/{linhaId:guid}"), ProducesResponseType(204)]
    public async Task<IActionResult> DefinirLinha(Guid linhaId, TarifaValorRequest body, CancellationToken ct)
    { await service.DefinirAsync(null, linhaId, body.Valor, ct); return NoContent(); }

    /// <summary>Remove a tarifa especifica; a linha volta a herdar o modal.</summary>
    [HttpDelete("linhas/{linhaId:guid}"), ProducesResponseType(204)]
    public async Task<IActionResult> RemoverLinha(Guid linhaId, CancellationToken ct)
    { await service.RemoverAsync(null, linhaId, ct); return NoContent(); }

    /// <summary>Cadastra forma de pagamento no catalogo. Duplicata normalizada retorna 409.</summary>
    [HttpPost("formas-pagamento"), ProducesResponseType(typeof(FormaPagamentoResposta), 201)]
    public async Task<ActionResult<FormaPagamentoResposta>> CriarForma(FormaPagamentoRequest body, CancellationToken ct)
    { var forma = await service.CriarFormaAsync(body.Nome, body.Icone, body.Cor, ct); return Created("/admin/tarifas/formas-pagamento", forma); }

    /// <summary>Substitui nome e aparencia da forma; null remove icone ou cor.</summary>
    [HttpPut("formas-pagamento/{id:guid}"), ProducesResponseType(typeof(FormaPagamentoResposta), 200)]
    public async Task<ActionResult<FormaPagamentoResposta>> AtualizarForma(Guid id, FormaPagamentoRequest body, CancellationToken ct) =>
        Ok(await service.AtualizarFormaAsync(id, body.Nome, body.Icone, body.Cor, ct));

    /// <summary>Exclui a forma do catalogo, desvinculando de modais e linhas na mesma transacao.</summary>
    [HttpDelete("formas-pagamento/{id:guid}")]
    [ProducesResponseType(typeof(ExclusaoFormaPagamentoResposta), 200)]
    public async Task<ActionResult<ExclusaoFormaPagamentoResposta>> ExcluirForma(Guid id, CancellationToken ct) =>
        Ok(new ExclusaoFormaPagamentoResposta(await service.ExcluirFormaAsync(id, ct)));

    [HttpPut("modais/{modalId:guid}/formas-pagamento/{formaPagamentoId:guid}"), ProducesResponseType(204)]
    public async Task<IActionResult> VincularModal(Guid modalId, Guid formaPagamentoId, CancellationToken ct)
    { await service.VincularAsync(modalId, null, formaPagamentoId, false, ct); return NoContent(); }

    [HttpDelete("modais/{modalId:guid}/formas-pagamento/{formaPagamentoId:guid}"), ProducesResponseType(204)]
    public async Task<IActionResult> DesvincularModal(Guid modalId, Guid formaPagamentoId, CancellationToken ct)
    { await service.VincularAsync(modalId, null, formaPagamentoId, true, ct); return NoContent(); }

    [HttpPut("linhas/{linhaId:guid}/formas-pagamento/{formaPagamentoId:guid}"), ProducesResponseType(204)]
    public async Task<IActionResult> VincularLinha(Guid linhaId, Guid formaPagamentoId, CancellationToken ct)
    { await service.VincularAsync(null, linhaId, formaPagamentoId, false, ct); return NoContent(); }

    [HttpDelete("linhas/{linhaId:guid}/formas-pagamento/{formaPagamentoId:guid}"), ProducesResponseType(204)]
    public async Task<IActionResult> DesvincularLinha(Guid linhaId, Guid formaPagamentoId, CancellationToken ct)
    { await service.VincularAsync(null, linhaId, formaPagamentoId, true, ct); return NoContent(); }

    /// <summary>
    /// Vincula ou desvincula formas de pagamento em varias linhas de uma
    /// vez, para a selecao multipla das excecoes. Transacional e
    /// idempotente: id inexistente retorna 404 sem escrita parcial.
    /// Limites: 1 a 1000 linhas distintas e 1 a 32 formas distintas;
    /// duplicados no corpo sao deduplicados.
    /// </summary>
    [HttpPost("linhas/formas-pagamento/lote")]
    [ProducesResponseType(typeof(VinculoLoteResposta), 200)]
    public async Task<ActionResult<VinculoLoteResposta>> VincularLote(VinculoLoteRequest body, CancellationToken ct) =>
        Ok(await service.VincularLoteAsync(body.LinhaIds, body.FormaPagamentoIds, body.Vincular!.Value, ct));
}
