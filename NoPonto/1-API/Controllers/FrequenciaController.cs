using System.Collections.Concurrent;
using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.GPS;
using NoPonto.Data.Repositories;

namespace NoPonto.API.Controllers;

// Frequencia observada do padrao, para a tela da linha: 24 horas por tipo
// de dia com passagens, intervalo tipico (mediana aproximada pelo
// histograma), faixa p25-p75 e viagens por hora derivadas da mediana.
// Leitura publica e cacheada (memoria do processo + Cache-Control); o
// agregado muda devagar, entao 5 minutos de cache nao escondem nada.
// Celula sem amostra minima responde medindo=true e numeros nulos, nunca
// intervalo inventado.
[ApiController]
[Route("frequencia")]
[Produces("application/json")]
public sealed class FrequenciaController(FrequenciaService frequencia,
    FrequenciaRepository repository) : ControllerBase
{
    private static readonly TimeSpan ValidadeCache = TimeSpan.FromMinutes(5);
    private const int MaxEntradasCache = 2000;
    private static readonly ConcurrentDictionary<Guid,
        (DateTimeOffset ExpiraEm, FrequenciaResposta Resposta)> Cache = new();

    /// <summary>
    /// Frequencia observada da versao do padrao (a mesma chave da tela da
    /// linha e dos POIs por padrao). 404 se a versao nao existe.
    /// </summary>
    [HttpGet("por-padrao-versao/{padraoVersaoId:guid}")]
    [ProducesResponseType(typeof(FrequenciaResposta), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<FrequenciaResposta>> PorPadraoVersao(
        Guid padraoVersaoId, CancellationToken ct)
    {
        Response.Headers.CacheControl = "public, max-age=300";
        if (Cache.TryGetValue(padraoVersaoId, out var entrada)
            && entrada.ExpiraEm > DateTimeOffset.UtcNow)
            return Ok(entrada.Resposta);

        var identidade = await repository.IdentidadeDoPadraoAsync(padraoVersaoId, ct);
        if (identidade is null) return NotFound();
        var celulas = await repository.ListarDoPadraoAsync(padraoVersaoId, ct);
        var resposta = FrequenciaResposta.De(identidade, celulas,
            frequencia.Estado(), DateTimeOffset.UtcNow);
        if (Cache.Count >= MaxEntradasCache) Cache.Clear();
        Cache[padraoVersaoId] = (DateTimeOffset.UtcNow.Add(ValidadeCache), resposta);
        return Ok(resposta);
    }
}

public sealed record FrequenciaResposta(
    Guid PadraoVersaoId, Guid PadraoOperacionalId, Guid SentidoId,
    string CodigoLinha,
    // Coleta ligada e viva neste processo; desligada, o que ja foi medido
    // continua respondendo, com atualizadoEmUtc parado.
    bool ColetaAtiva,
    // Nenhuma celula com amostra minima ainda: a tela mostra "medindo".
    bool Medindo,
    int MinAmostraIntervalos,
    DateTimeOffset? AtualizadoEmUtc,
    DateTimeOffset GeradoEmUtc,
    IReadOnlyList<FrequenciaTipoDiaResposta> TiposDia)
{
    public static FrequenciaResposta De(FrequenciaPadraoIdentidade identidade,
        IReadOnlyList<FrequenciaAgregado> celulas, FrequenciaEstado estado,
        DateTimeOffset agora)
    {
        var porChave = celulas.ToDictionary(c => (c.TipoDia, c.Hora));
        var tipos = new[] { "util", "sabado", "domingo" }
            .Select(tipo => new FrequenciaTipoDiaResposta(tipo,
                Enumerable.Range(0, 24)
                    .Select(hora => FrequenciaHoraResposta.De(
                        porChave.GetValueOrDefault((tipo, hora)),
                        hora, estado.MinAmostraIntervalos))
                    .ToArray()))
            .ToArray();
        return new FrequenciaResposta(
            identidade.PadraoVersaoId, identidade.PadraoOperacionalId,
            identidade.SentidoId, identidade.CodigoLinha,
            estado.Ativo,
            tipos.All(t => t.Horas.All(h => h.Medindo)),
            estado.MinAmostraIntervalos,
            celulas.Count == 0 ? null : celulas.Max(c => c.AtualizadoEmUtc),
            agora, tipos);
    }
}

public sealed record FrequenciaTipoDiaResposta(
    string TipoDia, IReadOnlyList<FrequenciaHoraResposta> Horas);

public sealed record FrequenciaHoraResposta(
    int Hora,
    // Viagens observadas cruzando o meio do tracado nesta celula.
    long Passagens,
    // Intervalos entre veiculos consecutivos que sustentam os numeros.
    long AmostraIntervalos,
    int DiasObservados,
    bool Medindo,
    double? IntervaloTipicoMinutos,
    double? IntervaloP25Minutos,
    double? IntervaloP75Minutos,
    double? IntervaloMedioMinutos,
    // 60 / intervalo tipico; nulo enquanto medindo.
    double? ViagensPorHora,
    DateTimeOffset? AtualizadoEmUtc)
{
    public static FrequenciaHoraResposta De(FrequenciaAgregado? celula,
        int hora, int minAmostra)
    {
        if (celula is null)
            return new FrequenciaHoraResposta(hora, 0, 0, 0, true,
                null, null, null, null, null, null);
        var medindo = celula.Intervalos < minAmostra;
        double? Minutos(double? segundos) => medindo || segundos is null
            ? null : Math.Round(segundos.Value / 60, 1);
        var tipico = Minutos(FrequenciaAgregado.PercentilSegundos(
            celula.HistogramaIntervalos, 0.5));
        return new FrequenciaHoraResposta(
            hora, celula.Passagens, celula.Intervalos, celula.DiasObservados,
            medindo, tipico,
            Minutos(FrequenciaAgregado.PercentilSegundos(
                celula.HistogramaIntervalos, 0.25)),
            Minutos(FrequenciaAgregado.PercentilSegundos(
                celula.HistogramaIntervalos, 0.75)),
            medindo || celula.Intervalos == 0 ? null
                : Math.Round(celula.SomaIntervalosSegundos / celula.Intervalos / 60, 1),
            tipico is > 0 ? Math.Round(60 / tipico.Value, 1) : null,
            celula.AtualizadoEmUtc);
    }
}
