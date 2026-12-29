using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.DTOs.Rotas;
using NoPonto.Application.Rotas;

namespace NoPonto.API.Controllers;

// Rotas multimodais em sombra, so para o painel admin medir a
// qualidade do calculo antes de qualquer tela no app. Protegida pela
// chave de admin ou sessao do painel, como as demais rotas em /admin.
// Fica fora da pasta Controllers/Admin, excluida da compilacao.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/rotas")]
[Produces("application/json")]
[ProducesResponseType(typeof(ProblemDetails), 400)]
[ProducesResponseType(typeof(ProblemDetails), 401)]
[ProducesResponseType(503)]
public sealed class AdminRotasController(
    RotaDiretaService service, BuscaLugaresService buscaLugares) : ControllerBase
{
    private static readonly JsonSerializerOptions JsonProgressivo = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// Autocomplete de origem/destino: POIs e paradas da base, mais
    /// ruas, endereços e locais conhecidos do OpenStreetMap na
    /// região do Rio, ordenados pela relevância. Sigla conhecida
    /// expande (UVA acha a Universidade Veiga de Almeida) e endereço
    /// com número é buscado como endereço.
    /// </summary>
    [HttpGet("lugares"), ProducesResponseType(typeof(LugaresBuscaResposta), 200)]
    public async Task<ActionResult<LugaresBuscaResposta>> Lugares(
        [FromQuery] string? q, CancellationToken ct) =>
        Ok(await buscaLugares.BuscarAsync(q, ct));

    /// <summary>
    /// Rotas entre origem e destino: diretas e com até duas
    /// baldeações (maximoBaldeacoes, padrão 2; troca na mesma
    /// parada ou com caminhada curta entre paradas próximas),
    /// misturadas, diversas por assinatura modal e ordenadas pelo
    /// critério pedido. linhasPreferidas (ex.: ["brt:10","brt:12"])
    /// ganham bônus de ordenação sem mudar o tempo exibido;
    /// linhasForcadas (ex.: ["brt:22","metro:1"]) precisam ser
    /// usadas na ordem, senão rotas vem vazia com o motivo.
    /// Paradas próximas por PostGIS dentro de raioCaminhadaMetros
    /// (padrão 800, máximo 2000), só versão atual do padrão e
    /// embarque antes do desembarque na ordem do sentido em cada
    /// perna. Tempos estimados e rotulados nas etapas: caminhada
    /// em linha reta, espera assumida por embarque, penalidade de
    /// troca e viagem pela velocidade típica. Cada rota traz tipo
    /// (direta/baldeacao), numeroBaldeacoes, pernas com geometria
    /// recortada e paradas, trocas com todas as trocas e troca com
    /// a primeira (formato antigo). Sem rota, rotas vem vazia e
    /// motivoSemRota explica o motivo.
    /// </summary>
    [HttpPost("direta"), ProducesResponseType(typeof(RotasDiretaResposta), 200)]
    public async Task<ActionResult<RotasDiretaResposta>> Direta(
        RotaDiretaRequest? body, CancellationToken ct)
    {
        try { return Ok(await service.CalcularAsync(body, ct)); }
        catch (ArgumentException ex)
        {
            return BadRequest(new ProblemDetails { Status = 400, Title = ex.Message });
        }
    }

    /// <summary>
    /// Mesmo cálculo da rota direta, progressivo em NDJSON
    /// (application/x-ndjson, uma linha JSON por evento): com
    /// maximoBaldeacoes 2, primeiro sai o evento parcial
    /// (tipo "parcial", completa false, direta e uma baldeação) e
    /// depois o final (tipo "final", completa true, até duas
    /// baldeações), que pode trocar a lista. Cada evento traz
    /// rotas e motivoSemRota no mesmo formato da resposta comum,
    /// então a tela mostra o parcial e substitui pelo final sem
    /// outro adaptador. Pedido inválido responde 400 antes de
    /// abrir o fluxo; falha no meio sai como evento tipo "erro".
    /// </summary>
    [HttpPost("direta/progressivo")]
    [Produces("application/x-ndjson")]
    [ProducesResponseType(typeof(RotasProgressoResposta), 200)]
    public async Task DiretaProgressiva(
        RotaDiretaRequest? body, CancellationToken ct)
    {
        var fluxoAberto = false;
        async Task Emitir(RotasProgressoResposta evento)
        {
            if (!fluxoAberto)
            {
                fluxoAberto = true;
                Response.StatusCode = StatusCodes.Status200OK;
                Response.ContentType = "application/x-ndjson; charset=utf-8";
                Response.Headers.CacheControl = "no-cache";
                Response.Headers["X-Accel-Buffering"] = "no";
            }
            var linha = JsonSerializer.Serialize(evento, JsonProgressivo) + "\n";
            await Response.Body.WriteAsync(Encoding.UTF8.GetBytes(linha), ct);
            await Response.Body.FlushAsync(ct);
        }
        try
        {
            await service.CalcularProgressivoAsync(body, Emitir, ct);
        }
        catch (ArgumentException ex) when (!fluxoAberto)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            Response.ContentType = "application/problem+json";
            var problema = JsonSerializer.Serialize(
                new ProblemDetails { Status = 400, Title = ex.Message },
                JsonProgressivo);
            await Response.Body.WriteAsync(Encoding.UTF8.GetBytes(problema), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Cliente fechou a tela: nada a entregar.
        }
        catch (Exception) when (fluxoAberto)
        {
            // Parcial já entregue continua válido na tela; o erro
            // avisa que o final não vem, sem derrubar a conexão.
            try
            {
                await Emitir(new RotasProgressoResposta(
                    "erro", "final", true, 2, [],
                    "Falha ao calcular rotas com duas baldeações; vale o resultado parcial já mostrado."));
            }
            catch (OperationCanceledException) { }
        }
    }
}
