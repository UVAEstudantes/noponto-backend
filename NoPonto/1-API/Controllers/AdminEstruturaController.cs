using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using NoPonto.Application.AdminEstrutura;
using NoPonto.Application.EstruturaCurada;
using NoPonto.Application.DTOs.Compartilhado;
using NoPonto.Application.DTOs.EstruturaAdmin;

namespace NoPonto.API.Controllers;

public sealed class AdminEstruturaErrorFilter : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        if (context.Exception is not AdminEstruturaException error) return;
        var problem = new ProblemDetails { Status = error.Status, Title = error.Message };
        if (error.Codigo is not null) problem.Extensions["codigo"] = error.Codigo;
        context.Result = new ObjectResult(problem) { StatusCode = error.Status };
        context.ExceptionHandled = true;
    }
}

// Area de estrutura do painel admin: linhas, itinerarios (padroes e
// versoes) e paradas. Leitura paginada com ordenacao declarativa e
// escrita segura: versao nova imutavel com CAS na publicacao e pino
// de parada movido no lugar, tudo auditado. Protegida pela chave de
// admin ou sessao do painel, como as demais rotas em /admin. Fica
// fora da pasta Controllers/Admin, excluida da compilacao no csproj.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/estrutura")]
[Produces("application/json")]
[AdminEstruturaErrorFilter]
[ProducesResponseType(typeof(ProblemDetails), 400)]
[ProducesResponseType(typeof(ProblemDetails), 401)]
[ProducesResponseType(typeof(ProblemDetails), 404)]
[ProducesResponseType(typeof(ProblemDetails), 409)]
[ProducesResponseType(503)]
public sealed class AdminEstruturaController(AdminEstruturaService service, EstruturaCuradaImportService? estruturaCurada = null) : ControllerBase
{
    // Via de acesso gravada pelo ChaveAdminMiddleware: sessao do painel
    // ou chave de admin. Sem middleware (teste direto), vale chave.
    private string Ator =>
        HttpContext.Items.TryGetValue("AdminAtor", out var ator) && ator is string texto
            ? texto : "chave";

    /// <summary>Importa a estrutura curada de VLT e metrô (idempotente).</summary>
    [HttpPost("importar-vlt-metro")]
    public async Task<ActionResult<EstruturaCuradaReport>> ImportarVltMetro(CancellationToken ct)
        => estruturaCurada is null ? StatusCode(503) : Ok(await estruturaCurada.ImportAsync(ct));

    /// <summary>Importa a estrutura curada das barcas (idempotente).</summary>
    [HttpPost("importar-barcas")]
    public async Task<ActionResult<EstruturaCuradaReport>> ImportarBarcas(CancellationToken ct)
        => estruturaCurada is null ? StatusCode(503) : Ok(await estruturaCurada.ImportBarcasAsync(ct));

    /// <summary>Modais com a quantidade de linhas de cada um.</summary>
    [HttpGet("modais")]
    [ProducesResponseType(typeof(IReadOnlyList<ModalEstruturaAdminResposta>), 200)]
    public async Task<ActionResult<IReadOnlyList<ModalEstruturaAdminResposta>>> ListarModais(
        CancellationToken ct) => Ok(await service.ListarModaisAsync(ct));

    /// <summary>
    /// Linhas paginadas. Filtros: busca (codigo ou nome, sem acento),
    /// modalId, tipoRota e comExcecaoTarifa. Ordenacao declarativa,
    /// "-" e decrescente: codigo, nome, modal, qtdParadas. Padrao
    /// "codigo", pageSize de 1 a 100 (padrao 50).
    /// </summary>
    [HttpGet("linhas")]
    [ProducesResponseType(typeof(PaginacaoRespostaDTO<LinhaEstruturaAdminResposta>), 200)]
    public async Task<ActionResult<PaginacaoRespostaDTO<LinhaEstruturaAdminResposta>>> ListarLinhas(
        [FromQuery] string? busca, [FromQuery] Guid? modalId, [FromQuery] string? tipoRota,
        [FromQuery] bool? comExcecaoTarifa, [FromQuery] int? page, [FromQuery] int? pageSize,
        [FromQuery] string? ordenar, CancellationToken ct) =>
        Ok(await service.ListarLinhasAsync(busca, modalId, tipoRota, comExcecaoTarifa,
            page, pageSize, ordenar, ct));

    /// <summary>Linha com sentidos, padroes e tarifa resumida, sem geometria.</summary>
    [HttpGet("linhas/{linhaId:guid}")]
    [ProducesResponseType(typeof(LinhaDetalheEstruturaAdminResposta), 200)]
    public async Task<ActionResult<LinhaDetalheEstruturaAdminResposta>> BuscarLinha(
        Guid linhaId, CancellationToken ct) =>
        Ok(await service.BuscarLinhaAsync(linhaId, ct));

    /// <summary>Padrao operacional com o historico resumido de versoes.</summary>
    [HttpGet("padroes/{padraoOperacionalId:guid}")]
    [ProducesResponseType(typeof(PadraoDetalheEstruturaAdminResposta), 200)]
    public async Task<ActionResult<PadraoDetalheEstruturaAdminResposta>> BuscarPadrao(
        Guid padraoOperacionalId, CancellationToken ct) =>
        Ok(await service.BuscarPadraoAsync(padraoOperacionalId, ct));

    /// <summary>
    /// Versao com geometria GeoJSON e ocorrencias ordenadas. modo=mapa
    /// (padrao) simplifica a geometria para exibicao; modo=edicao
    /// devolve a geometria integral. Coordenadas com 7 casas.
    /// </summary>
    [HttpGet("versoes/{versaoId:guid}")]
    [ProducesResponseType(typeof(VersaoDetalheEstruturaAdminResposta), 200)]
    public async Task<ActionResult<VersaoDetalheEstruturaAdminResposta>> BuscarVersao(
        Guid versaoId, [FromQuery] string? modo, CancellationToken ct) =>
        Ok(await service.BuscarVersaoAsync(versaoId, modo, ct));

    /// <summary>
    /// Paradas paginadas. Filtros: busca (nome ou codigo, sem acento) e
    /// modalId (modal da parada ou das linhas atuais que a usam).
    /// Ordenacao declarativa: nome, codigo. Padrao "nome", pageSize de
    /// 1 a 100 (padrao 50).
    /// </summary>
    [HttpGet("paradas")]
    [ProducesResponseType(typeof(PaginacaoRespostaDTO<ParadaEstruturaAdminResposta>), 200)]
    public async Task<ActionResult<PaginacaoRespostaDTO<ParadaEstruturaAdminResposta>>> ListarParadas(
        [FromQuery] string? busca, [FromQuery] Guid? modalId, [FromQuery] int? page,
        [FromQuery] int? pageSize, [FromQuery] string? ordenar, CancellationToken ct) =>
        Ok(await service.ListarParadasAsync(busca, modalId, page, pageSize, ordenar, ct));

    /// <summary>Paradas num raio do ponto, da mais perto para a mais longe.</summary>
    [HttpGet("paradas/proximas")]
    [ProducesResponseType(typeof(IReadOnlyList<ParadaProximaEstruturaAdminResposta>), 200)]
    public async Task<ActionResult<IReadOnlyList<ParadaProximaEstruturaAdminResposta>>> ListarParadasProximas(
        [FromQuery] double? latitude, [FromQuery] double? longitude,
        [FromQuery] double? raioMetros, [FromQuery] int? limite, CancellationToken ct) =>
        Ok(await service.ListarParadasProximasAsync(latitude, longitude, raioMetros, limite, ct));

    /// <summary>Parada com o impacto: padroes atuais que a usam.</summary>
    [HttpGet("paradas/{paradaId:guid}")]
    [ProducesResponseType(typeof(ParadaDetalheEstruturaAdminResposta), 200)]
    public async Task<ActionResult<ParadaDetalheEstruturaAdminResposta>> BuscarParada(
        Guid paradaId, CancellationToken ct) =>
        Ok(await service.BuscarParadaAsync(paradaId, ct));

    /// <summary>
    /// Move o pino da parada no lugar, com auditoria. Movimento acima
    /// de 2 km exige confirmarDistanciaGrande=true. Justificativa
    /// obrigatoria. Devolve o impacto nas linhas atuais.
    /// </summary>
    [HttpPut("paradas/{paradaId:guid}/localizacao")]
    [ProducesResponseType(typeof(MoverParadaAdminResposta), 200)]
    public async Task<ActionResult<MoverParadaAdminResposta>> MoverParada(
        Guid paradaId, MoverParadaAdminRequest body, CancellationToken ct) =>
        Ok(await service.MoverParadaAsync(paradaId, body, Ator, ct));

    /// <summary>
    /// Cria versao nova do padrao a partir da versao base (CAS em
    /// versaoBaseId, 409 se a atual mudou). Geometria e ocorrencias
    /// omitidas sao copiadas da base. publicar=true troca a versao
    /// atual na mesma transacao; publicar=false grava rascunho
    /// PENDENTE. Conteudo identico a versao existente reutiliza ela.
    /// </summary>
    [HttpPost("padroes/{padraoOperacionalId:guid}/versoes")]
    [ProducesResponseType(typeof(NovaVersaoPadraoAdminResposta), 201)]
    public async Task<ActionResult<NovaVersaoPadraoAdminResposta>> CriarVersao(
        Guid padraoOperacionalId, NovaVersaoPadraoAdminRequest body, CancellationToken ct)
    {
        var resposta = await service.CriarVersaoAsync(padraoOperacionalId, body, Ator, ct);
        return Created($"/admin/estrutura/versoes/{resposta.VersaoId}", resposta);
    }

    /// <summary>
    /// Publica uma versao existente do padrao (rascunho ou rollback)
    /// com CAS em versaoEsperadaId, 409 se a atual mudou.
    /// </summary>
    [HttpPost("padroes/{padraoOperacionalId:guid}/versoes/{versaoId:guid}/publicar")]
    [ProducesResponseType(typeof(PublicarVersaoPadraoAdminResposta), 200)]
    public async Task<ActionResult<PublicarVersaoPadraoAdminResposta>> PublicarVersao(
        Guid padraoOperacionalId, Guid versaoId, PublicarVersaoPadraoAdminRequest body,
        CancellationToken ct) =>
        Ok(await service.PublicarVersaoAsync(padraoOperacionalId, versaoId, body, Ator, ct));

    /// <summary>
    /// Ativa uma versao do padrao em teste por tempo limitado
    /// (duracaoMinutos de 1 a 60, padrao 10), com CAS em
    /// versaoEsperadaId. Sem confirmacao no prazo, a versao atual
    /// volta sozinha para a anterior. Devolve o detalhe do padrao,
    /// incluindo o campo teste. 409 teste_em_andamento se ja houver
    /// teste vigente; versao REJEITADA nao ativa.
    /// </summary>
    [HttpPost("padroes/{padraoOperacionalId:guid}/versoes/{versaoId:guid}/ativar-teste")]
    [ProducesResponseType(typeof(PadraoDetalheEstruturaAdminResposta), 200)]
    public async Task<ActionResult<PadraoDetalheEstruturaAdminResposta>> AtivarTesteVersao(
        Guid padraoOperacionalId, Guid versaoId,
        AtivarTesteVersaoPadraoAdminRequest body, CancellationToken ct) =>
        Ok(await service.AtivarTesteVersaoAsync(padraoOperacionalId, versaoId, body, Ator, ct));

    /// <summary>
    /// Confirma o teste vigente do padrao: a versao em teste fica
    /// definitiva. Devolve o detalhe do padrao, com teste nulo.
    /// Sem teste vigente, 409 sem_teste_em_andamento.
    /// </summary>
    [HttpPost("padroes/{padraoOperacionalId:guid}/teste/confirmar")]
    [ProducesResponseType(typeof(PadraoDetalheEstruturaAdminResposta), 200)]
    public async Task<ActionResult<PadraoDetalheEstruturaAdminResposta>> ConfirmarTeste(
        Guid padraoOperacionalId, DecisaoTestePadraoAdminRequest body,
        CancellationToken ct) =>
        Ok(await service.ConfirmarTesteAsync(padraoOperacionalId, body, Ator, ct));

    /// <summary>
    /// Recusa o teste vigente do padrao: a versao atual volta para a
    /// anterior guardada. Devolve o detalhe do padrao, com teste
    /// nulo. Sem teste vigente, 409 sem_teste_em_andamento.
    /// </summary>
    [HttpPost("padroes/{padraoOperacionalId:guid}/teste/recusar")]
    [ProducesResponseType(typeof(PadraoDetalheEstruturaAdminResposta), 200)]
    public async Task<ActionResult<PadraoDetalheEstruturaAdminResposta>> RecusarTeste(
        Guid padraoOperacionalId, DecisaoTestePadraoAdminRequest body,
        CancellationToken ct) =>
        Ok(await service.RecusarTesteAsync(padraoOperacionalId, body, Ator, ct));

    /// <summary>
    /// Auditoria das escritas de estrutura, paginada. Filtros: linhaId,
    /// padraoOperacionalId e paradaId. Ordenacao declarativa:
    /// criadoEmUtc, acao. Padrao "-criadoEmUtc", pageSize de 1 a 100
    /// (padrao 25).
    /// </summary>
    [HttpGet("auditoria")]
    [ProducesResponseType(typeof(PaginacaoRespostaDTO<AuditoriaEstruturaAdminResposta>), 200)]
    public async Task<ActionResult<PaginacaoRespostaDTO<AuditoriaEstruturaAdminResposta>>> ListarAuditoria(
        [FromQuery] Guid? linhaId, [FromQuery] Guid? padraoOperacionalId,
        [FromQuery] Guid? paradaId, [FromQuery] int? page, [FromQuery] int? pageSize,
        [FromQuery] string? ordenar, CancellationToken ct) =>
        Ok(await service.ListarAuditoriaAsync(linhaId, padraoOperacionalId, paradaId,
            page, pageSize, ordenar, ct));
}
