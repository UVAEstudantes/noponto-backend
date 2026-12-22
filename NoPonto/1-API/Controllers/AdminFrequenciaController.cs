using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.GPS;
using NoPonto.Data.Repositories;

namespace NoPonto.API.Controllers;

// Amostra e cobertura da coleta de frequencia para o painel. Protegido
// pela chave de admin, como as demais rotas em /admin.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/frequencia")]
[Produces("application/json")]
public sealed class AdminFrequenciaController(FrequenciaService frequencia,
    FrequenciaRepository repository) : ControllerBase
{
    /// <summary>
    /// Estado da coleta, armazenamento, cobertura por padrao (maiores
    /// passagens primeiro) e amostra por tipo de dia x hora para o
    /// grafico do painel. Filtro opcional por linha, ex.: 838, valendo
    /// para cobertura e por hora.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(AdminFrequenciaResposta), 200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<AdminFrequenciaResposta>> Cobertura(
        [FromQuery] string? linha, [FromQuery] int limite = 100,
        CancellationToken ct = default)
    {
        if (limite is < 1 or > 500)
            return BadRequest(new
            {
                mensagem = "limite deve estar entre 1 e 500."
            });
        var filtro = string.IsNullOrWhiteSpace(linha) ? null : linha.Trim();
        var estado = frequencia.Estado();
        var armazenamento = await repository.ArmazenamentoAsync(ct);
        var porHora = await repository.PorHoraAsync(
            filtro, estado.MinAmostraIntervalos, ct);
        // Um a mais para saber se a lista truncou no limite.
        var cobertura = await repository.CoberturaAsync(filtro, limite + 1, ct);
        return Ok(new AdminFrequenciaResposta(
            DateTimeOffset.UtcNow, filtro,
            AdminFrequenciaEstadoDto.De(estado),
            new AdminFrequenciaArmazenamentoDto(
                armazenamento.TamanhoBytes, armazenamento.Celulas,
                armazenamento.Padroes, armazenamento.Linhas,
                armazenamento.Passagens, armazenamento.Intervalos,
                armazenamento.PrimeiraObservacaoEmUtc,
                armazenamento.UltimaAtualizacaoEmUtc),
            cobertura.Count > limite,
            cobertura.Take(limite)
                .Select(AdminFrequenciaCoberturaDto.De).ToArray(),
            porHora.Select(h => AdminFrequenciaPorHoraDto.De(
                h, estado.MinAmostraIntervalos)).ToArray()));
    }
}

public sealed record AdminFrequenciaResposta(
    DateTimeOffset GeradoEmUtc, string? Linha,
    AdminFrequenciaEstadoDto Coleta,
    AdminFrequenciaArmazenamentoDto Armazenamento,
    bool CoberturaTruncada,
    IReadOnlyList<AdminFrequenciaCoberturaDto> Cobertura,
    IReadOnlyList<AdminFrequenciaPorHoraDto> PorHora);

public sealed record AdminFrequenciaEstadoDto(
    bool Ativo, bool Habilitado, bool ConfiguracaoValida, bool ParadoPorTeto,
    int OrcamentoMb, int FlushSegundos, int MinAmostraIntervalos,
    string[] LinhasAmostradas, string[] LinhasSempreAmostradas,
    int ViagensAcompanhadas, int PadroesAcompanhados, int CelulasDelta,
    long EventosObservados, long Cruzamentos, long IntervalosRegistrados,
    long Descartados, long Duplicados, long DescartesOverflow,
    DateTimeOffset? UltimoCruzamentoEm, DateTimeOffset? UltimoFlushEm,
    long TotalFlushes, long UltimoTamanhoBytes,
    DateTimeOffset? UltimoErroFlushEm, string? UltimoErroFlushTipo)
{
    public static AdminFrequenciaEstadoDto De(FrequenciaEstado e) => new(
        e.Ativo, e.Habilitado, e.ConfiguracaoValida, e.ParadoPorTeto,
        e.OrcamentoMb, e.FlushSegundos, e.MinAmostraIntervalos,
        e.LinhasAmostradas, e.LinhasSempreAmostradas,
        e.ViagensAcompanhadas, e.PadroesAcompanhados, e.CelulasDelta,
        e.EventosObservados, e.Cruzamentos, e.IntervalosRegistrados,
        e.Descartados, e.Duplicados, e.DescartesOverflow,
        e.UltimoCruzamentoEm, e.UltimoFlushEm, e.TotalFlushes,
        e.UltimoTamanhoBytes, e.UltimoErroFlushEm, e.UltimoErroFlushTipo);
}

public sealed record AdminFrequenciaArmazenamentoDto(
    long TamanhoBytes, long Celulas, long Padroes, long Linhas,
    long Passagens, long Intervalos,
    DateTimeOffset? PrimeiraObservacaoEmUtc,
    DateTimeOffset? UltimaAtualizacaoEmUtc);

public sealed record AdminFrequenciaCoberturaDto(
    string CodigoLinha, Guid SentidoId, Guid PadraoVersaoId,
    long Passagens, long Intervalos, long CelulasComIntervalo,
    int DiasObservadosMax,
    DateTimeOffset? PrimeiraObservacaoEmUtc,
    DateTimeOffset? UltimaAtualizacaoEmUtc)
{
    public static AdminFrequenciaCoberturaDto De(FrequenciaCoberturaPadrao c) =>
        new(c.CodigoLinha, c.SentidoId, c.PadraoVersaoId, c.Passagens,
            c.Intervalos, c.CelulasComIntervalo, c.DiasObservadosMax,
            c.PrimeiraObservacaoEmUtc, c.UltimaAtualizacaoEmUtc);
}

// Faixa tipo de dia x hora do recorte (linha filtrada ou total). Mediana
// e p25/p75 sao do recorte somado, nao de um padrao: so saem quando a
// faixa fecha a amostra minima, senao vem null e o painel mostra so a
// amostra. Celulas prontas contam quantos padroes da faixa ja fecharam a
// amostra minima naquela hora.
public sealed record AdminFrequenciaPorHoraDto(
    string TipoDia, int Hora,
    long Passagens, long Intervalos, long Padroes, long Linhas,
    long Celulas, long CelulasComAmostraMinima,
    double? IntervaloMedianoMinutos,
    double? IntervaloP25Minutos,
    double? IntervaloP75Minutos)
{
    public static AdminFrequenciaPorHoraDto De(
        FrequenciaPorHora h, int minAmostraIntervalos)
    {
        var comAmostra = h.Intervalos >= minAmostraIntervalos;
        double? Minutos(double percentil) => comAmostra
            ? FrequenciaAgregado.PercentilSegundos(
                h.HistogramaIntervalos, percentil) is { } segundos
                ? Math.Round(segundos / 60, 1) : null
            : null;
        return new AdminFrequenciaPorHoraDto(
            h.TipoDia, h.Hora, h.Passagens, h.Intervalos, h.Padroes,
            h.Linhas, h.Celulas, h.CelulasComAmostraMinima,
            Minutos(0.5), Minutos(0.25), Minutos(0.75));
    }
}
