using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.DTOs.Rotas;
using NoPonto.Application.Rotas;

namespace NoPonto.API.Controllers;

// Acoes de rotas multimodais compartilhadas entre o painel admin
// (/admin/rotas, com chave/sessao) e o app (/rotas, publico com
// limite proprio por IP). O prefixo e a protecao ficam em cada
// controller concreto; o contrato e o calculo sao os mesmos, sem
// adaptador divergente entre adm e app.
[ApiController]
[Produces("application/json")]
[ProducesResponseType(typeof(ProblemDetails), 400)]
public abstract class RotasControllerBase(
    RotaDiretaService service, BuscaLugaresService buscaLugares)
    : ControllerBase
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
    /// baldeações na busca comum (maximoBaldeacoes, padrão 2;
    /// troca na mesma parada ou com caminhada curta entre
    /// paradas próximas), misturadas, diversas por assinatura
    /// modal e ordenadas pelo critério pedido. linhasPreferidas
    /// (ex.: ["brt:10","brt:12"]) ganham bônus de ordenação sem
    /// mudar o tempo exibido; linhasForcadas (ex.:
    /// ["brt:22","metro:1"], até 6) precisam ser usadas na
    /// ordem, senão rotas vem vazia com o motivo. Com 4 a 6
    /// linhas forçadas cobrindo todas as pernas
    /// (maximoBaldeacoes igual à quantidade - 1, até 5), a rota
    /// é exatamente essa cadeia dirigida, na ordem; acima de
    /// duas baldeações sem forçadas completas é erro.
    /// Paradas próximas por PostGIS dentro de raioCaminhadaMetros
    /// (padrão 1000, máximo 2000), só versão atual do padrão e
    /// embarque antes do desembarque na ordem do sentido em cada
    /// perna. Tempos estimados e rotulados nas etapas: caminhada
    /// em linha reta, espera assumida por embarque, penalidade de
    /// troca e viagem pela velocidade típica. Opções equivalentes
    /// (mesma estrutura, embarque, desembarque, modal e tarifa em
    /// cada perna, mudando só a linha) ocupam uma vaga só: as
    /// outras linhas vão em pernas[].alternativas com paradas,
    /// geometria, tempo de viagem, espera e tarifa próprios.
    /// linhaCodigo é o código guardado (ex.: TREM-SANTA-CRUZ,
    /// METRO-1) e linhaNomeExibicao, na rota, na perna e na
    /// alternativa, é o nome para mostrar (ex.: Trem Santa Cruz,
    /// Metrô Linha 1). Cada perna e alternativa traz
    /// geometriaAntesEmbarque e paradasAntesEmbarque: o trecho
    /// do padrão antes do embarque (até 12 km, no máximo 40
    /// paradas, sem a do embarque), de onde o veículo vem. Cada
    /// rota traz tipo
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
