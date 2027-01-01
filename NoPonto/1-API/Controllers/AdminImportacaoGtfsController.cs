using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.GTFS;

namespace NoPonto.API.Controllers;

// Importacao escopada de linhas novas do GTFS oficial, preparada no PC
// pela ferramenta de dados. Protegida pela chave de admin ou sessao do
// painel, como as demais rotas em /admin. Fica fora da pasta
// Controllers/Admin, excluida da compilacao no csproj.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/estrutura/importacao-gtfs")]
[Produces("application/json")]
[ProducesResponseType(typeof(ProblemDetails), 400)]
[ProducesResponseType(typeof(ProblemDetails), 401)]
[ProducesResponseType(typeof(ProblemDetails), 409)]
public sealed class AdminImportacaoGtfsController(ImportacaoGtfsEscopadaService service) : ControllerBase
{
    private string Ator =>
        HttpContext.Items.TryGetValue("AdminAtor", out var ator) && ator is string texto
            ? texto : "chave";

    /// <summary>Catalogo atual de linhas, identidades, tarifas e paradas resumidas.</summary>
    [HttpGet("catalogo")]
    [ProducesResponseType(typeof(CatalogoGtfsResposta), 200)]
    public async Task<ActionResult<CatalogoGtfsResposta>> Catalogo(CancellationToken ct)
    {
        var catalogo = await service.CatalogoAsync(ct);
        Response.Headers.ETag = $"\"{catalogo.CatalogoHash}\"";
        if (Request.Headers.IfNoneMatch.ToString().Trim('"') == catalogo.CatalogoHash)
            return StatusCode(StatusCodes.Status304NotModified);
        return Ok(catalogo);
    }

    /// <summary>
    /// Pacote GTFS escopado: modo=dry-run valida sem gravar; modo=aplicar
    /// exige confirmar=true e o preparacaoHash devolvido pelo dry-run.
    /// </summary>
    [HttpPost("pacotes")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(33 * 1024 * 1024)]
    [ProducesResponseType(typeof(PacoteGtfsResposta), 200)]
    [ProducesResponseType(typeof(PacoteGtfsResposta), 422)]
    public async Task<ActionResult<PacoteGtfsResposta>> Pacotes(
        IFormFile? arquivo,
        [FromForm] string? sha256,
        [FromForm] string? modo,
        [FromForm] bool confirmar,
        [FromForm] string? preparacaoHash,
        CancellationToken ct)
    {
        try
        {
            if (arquivo is null || arquivo.Length == 0)
                throw new ImportacaoGtfsException(400, "Envie o arquivo ZIP do pacote.");
            if (string.IsNullOrWhiteSpace(sha256))
                throw new ImportacaoGtfsException(400, "Informe o sha256 do pacote.");
            using var memoria = new MemoryStream();
            await arquivo.CopyToAsync(memoria, ct);
            var pacote = memoria.ToArray();
            PacoteGtfsResposta resposta;
            if (modo == "dry-run")
            {
                resposta = await service.DryRunAsync(pacote, sha256, ct);
                return Ok(resposta);
            }
            if (modo != "aplicar")
                throw new ImportacaoGtfsException(400, "modo deve ser dry-run ou aplicar.");
            if (!confirmar)
                throw new ImportacaoGtfsException(400, "Aplicar exige confirmar=true.");
            resposta = await service.AplicarAsync(pacote, sha256, preparacaoHash, Ator, ct);
            return resposta.PodeAplicar
                ? Ok(resposta)
                : StatusCode(StatusCodes.Status422UnprocessableEntity, resposta);
        }
        catch (ImportacaoGtfsException erro)
        {
            return StatusCode(erro.Status,
                new ProblemDetails { Status = erro.Status, Title = erro.Message });
        }
    }
}
