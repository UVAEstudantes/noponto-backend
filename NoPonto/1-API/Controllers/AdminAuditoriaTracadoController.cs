using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.AdminEstrutura;
using NoPonto.Application.DTOs.Compartilhado;
using NoPonto.Application.DTOs.EstruturaAdmin;

namespace NoPonto.API.Controllers;

// Auditoria de tracado fora da rua e importacao em lote do painel
// admin. Protegida pela chave de admin ou sessao do painel, como as
// demais rotas em /admin. Fica fora da pasta Controllers/Admin,
// excluida da compilacao no csproj.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/estrutura/auditoria-tracado")]
[Produces("application/json")]
[AdminEstruturaErrorFilter]
[ProducesResponseType(typeof(ProblemDetails), 400)]
[ProducesResponseType(typeof(ProblemDetails), 401)]
[ProducesResponseType(typeof(ProblemDetails), 404)]
[ProducesResponseType(typeof(ProblemDetails), 409)]
[ProducesResponseType(typeof(ProblemDetails), 413)]
public sealed class AdminAuditoriaTracadoController(AdminEstruturaService service)
    : ControllerBase
{
    private string Ator =>
        HttpContext.Items.TryGetValue("AdminAtor", out var ator) && ator is string texto
            ? texto : "chave";

    /// <summary>Resumo dos problemas nas versoes atuais.</summary>
    [HttpGet("resumo")]
    [ProducesResponseType(typeof(ResumoAuditoriaTracadoAdminResposta), 200)]
    public async Task<ActionResult<ResumoAuditoriaTracadoAdminResposta>> Resumo(
        CancellationToken ct) => Ok(await service.ResumoAuditoriaTracadoAsync(ct));

    /// <summary>
    /// Problemas agrupados por local (grade de ~300 m), do maior
    /// razao/excesso para o menor: primeira tela da auditoria.
    /// </summary>
    [HttpGet("locais")]
    [ProducesResponseType(typeof(IReadOnlyList<LocalAuditoriaTracadoAdminResposta>), 200)]
    public async Task<ActionResult<IReadOnlyList<LocalAuditoriaTracadoAdminResposta>>>
        ListarLocais([FromQuery] string? status, [FromQuery] bool? somenteVersaoAtual,
            CancellationToken ct) =>
        Ok(await service.ListarLocaisAuditoriaTracadoAsync(status, somenteVersaoAtual, ct));

    /// <summary>
    /// Problemas paginados. Filtros: busca (codigo/nome da linha ou rua),
    /// gravidade, classe (FORA_DA_RUA, CORTE_PROVAVEL,
    /// SEM_CONEXAO_NA_MALHA), status, linhaId, padraoVersaoId,
    /// provavelViaInterna, localChave e somenteVersaoAtual (padrao
    /// true). Ja-fora-do-detalhe fica escondido por padrao;
    /// incluirJaForaDoDetalhe=true mostra. Ordenacao declarativa:
    /// gravidade, score, extensao, distanciaMaxima, razao, excesso,
    /// linha, atualizadoEmUtc. Padrao "-gravidade,-score".
    /// </summary>
    [HttpGet("problemas")]
    [ProducesResponseType(typeof(PaginacaoRespostaDTO<ProblemaTracadoAdminResposta>), 200)]
    public async Task<ActionResult<PaginacaoRespostaDTO<ProblemaTracadoAdminResposta>>>
        ListarProblemas(
            [FromQuery] string? busca, [FromQuery] string? gravidade,
            [FromQuery] string? status, [FromQuery] Guid? linhaId,
            [FromQuery] Guid? padraoVersaoId, [FromQuery] bool? provavelViaInterna,
            [FromQuery] bool? somenteVersaoAtual, [FromQuery] string? classe,
            [FromQuery] string? localChave, [FromQuery] bool? incluirJaForaDoDetalhe,
            [FromQuery] int? page, [FromQuery] int? pageSize,
            [FromQuery] string? ordenar, CancellationToken ct) =>
        Ok(await service.ListarProblemasTracadoAsync(busca, gravidade, status, linhaId,
            padraoVersaoId, provavelViaInterna, somenteVersaoAtual,
            classe, localChave, incluirJaForaDoDetalhe, page, pageSize,
            ordenar, ct));

    /// <summary>Problema com a geometria do trecho e da rua sugerida.</summary>
    [HttpGet("problemas/{problemaId:guid}")]
    [ProducesResponseType(typeof(ProblemaTracadoAdminResposta), 200)]
    public async Task<ActionResult<ProblemaTracadoAdminResposta>> BuscarProblema(
        Guid problemaId, CancellationToken ct) =>
        Ok(await service.BuscarProblemaTracadoAsync(problemaId, ct));

    /// <summary>
    /// Aceita o problema (via interna real, tunel): sai dos abertos e
    /// nao volta em reimportacao do mesmo tracado. Justificativa
    /// obrigatoria, com auditoria.
    /// </summary>
    [HttpPost("problemas/{problemaId:guid}/aceitar")]
    [ProducesResponseType(typeof(ProblemaTracadoAdminResposta), 200)]
    public async Task<ActionResult<ProblemaTracadoAdminResposta>> AceitarProblema(
        Guid problemaId, DecisaoProblemaTracadoAdminRequest body, CancellationToken ct) =>
        Ok(await service.AceitarProblemaTracadoAsync(problemaId, body, Ator, ct));

    /// <summary>Reabre um problema aceito, com justificativa e auditoria.</summary>
    [HttpPost("problemas/{problemaId:guid}/reabrir")]
    [ProducesResponseType(typeof(ProblemaTracadoAdminResposta), 200)]
    public async Task<ActionResult<ProblemaTracadoAdminResposta>> ReabrirProblema(
        Guid problemaId, DecisaoProblemaTracadoAdminRequest body, CancellationToken ct) =>
        Ok(await service.ReabrirProblemaTracadoAsync(problemaId, body, Ator, ct));

    /// <summary>
    /// Cria lote de importacao em staging (AUDITORIA_TRACADO, SEMAFOROS
    /// ou POIS) com relatorio de validacao, sem gravar os dados. Mesmo
    /// conteudo devolve o lote existente. Teto de 16 MB de payload.
    /// </summary>
    [HttpPost("/admin/estrutura/importacoes")]
    [RequestSizeLimit(AdminEstruturaService.TetoPayloadLoteBytes + 1024 * 1024)]
    [ProducesResponseType(typeof(LoteImportacaoAdminResposta), 201)]
    [ProducesResponseType(typeof(LoteImportacaoAdminResposta), 200)]
    public async Task<ActionResult<LoteImportacaoAdminResposta>> CriarLote(
        NovoLoteImportacaoAdminRequest body, CancellationToken ct)
    {
        var resposta = await service.CriarLoteImportacaoAsync(body, Ator, ct);
        return resposta.JaExistia
            ? Ok(resposta)
            : Created($"/admin/estrutura/importacoes/{resposta.LoteId}", resposta);
    }

    /// <summary>Lote em staging com o relatorio guardado.</summary>
    [HttpGet("/admin/estrutura/importacoes/{loteId:guid}")]
    [ProducesResponseType(typeof(LoteImportacaoAdminResposta), 200)]
    public async Task<ActionResult<LoteImportacaoAdminResposta>> BuscarLote(
        Guid loteId, CancellationToken ct) =>
        Ok(await service.BuscarLoteImportacaoAsync(loteId, ct));

    /// <summary>
    /// Aplica o lote em uma transacao. Idempotente: lote ja aplicado
    /// devolve o relatorio gravado sem gravar de novo.
    /// </summary>
    [HttpPost("/admin/estrutura/importacoes/{loteId:guid}/aplicar")]
    [ProducesResponseType(typeof(LoteImportacaoAdminResposta), 200)]
    public async Task<ActionResult<LoteImportacaoAdminResposta>> AplicarLote(
        Guid loteId, CancellationToken ct) =>
        Ok(await service.AplicarLoteImportacaoAsync(loteId, Ator, ct));

    /// <summary>Descarta o lote pendente sem gravar os dados.</summary>
    [HttpPost("/admin/estrutura/importacoes/{loteId:guid}/descartar")]
    [ProducesResponseType(typeof(LoteImportacaoAdminResposta), 200)]
    public async Task<ActionResult<LoteImportacaoAdminResposta>> DescartarLote(
        Guid loteId, CancellationToken ct) =>
        Ok(await service.DescartarLoteImportacaoAsync(loteId, Ator, ct));
}
