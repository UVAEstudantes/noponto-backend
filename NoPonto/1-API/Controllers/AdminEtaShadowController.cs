using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.GPS;
using NoPonto.Data.Repositories;

namespace NoPonto.API.Controllers;

// Leitura dos agregados do shadow do ETA. Protegido pela chave de admin,
// como as demais rotas em /admin. Fica fora da pasta Controllers/Admin,
// que esta excluida da compilacao no csproj.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/eta-shadow")]
[Produces("application/json")]
public sealed class AdminEtaShadowController(EtaShadowService shadow,
    EtaShadowRepository repository,
    MemoriaVeiculoShadowService? memoriaVeiculo = null) : ControllerBase
{
    /// <summary>Visao geral do shadow: estado, memoria, flush, disco e totais.</summary>
    /// <param name="linha">Filtra totais e resumos por linha, ex.: 838.</param>
    /// <param name="ct">Cancelamento da requisicao.</param>
    [HttpGet]
    [ProducesResponseType<EtaShadowVisaoGeralDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<EtaShadowVisaoGeralDto>> VisaoGeral(
        [FromQuery] string? linha, CancellationToken ct)
    {
        var celulas = await repository.ListarAsync(ct, Limpar(linha));
        var armazenamento = await repository.ArmazenamentoAsync(ct);
        var estado = shadow.Estado();
        return Ok(new EtaShadowVisaoGeralDto(
            DateTimeOffset.UtcNow, Limpar(linha),
            estado.Ativo, estado.ParadoPorTeto, estado.Pendentes,
            estado.DescartesOverflow, shadow.Options.OrcamentoMb,
            EstadoDto.De(estado, shadow.Options),
            MemoriaDto.De(estado),
            FlushDto.De(estado, shadow.Options),
            ArmazenamentoDto.De(armazenamento, shadow.Options.OrcamentoMb),
            new AmostragemDto(shadow.Options.LinhasAmostradas,
                shadow.Options.AmostraOutrasLinhasPercentual,
                shadow.Options.IntervaloCapturaSegundos,
                shadow.Options.HorizonteMaximoMinutos,
                shadow.Options.ReguaHonesta),
            ColetaAutomaticaDto.De(estado, shadow.Options),
            EtaShadowTotais.De(celulas),
            PorLinha(celulas), PorHorizonte(celulas),
            memoriaVeiculo is null ? null
                : MemoriaVeiculoDto.De(memoriaVeiculo.Estado(DateTimeOffset.UtcNow))));
    }

    /// <summary>Resumao em uma tela: coleta viva, erro, cobertura e identidade.</summary>
    /// <param name="linha">Filtra por linha, ex.: 838. Sem filtro, rede amostrada.</param>
    /// <param name="ct">Cancelamento da requisicao.</param>
    [HttpGet("resumo")]
    [ProducesResponseType<EtaShadowResumoDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<EtaShadowResumoDto>> Resumo(
        [FromQuery] string? linha, CancellationToken ct)
    {
        var celulas = await repository.ListarAsync(ct, Limpar(linha));
        var armazenamento = await repository.ArmazenamentoAsync(ct);
        var estado = shadow.Estado();
        var totais = EtaShadowTotais.De(celulas);
        return Ok(new EtaShadowResumoDto(
            DateTimeOffset.UtcNow, Limpar(linha), estado.Ativo, estado.MotivoInativo,
            estado.Pendentes, estado.UltimoFlushEm, estado.UltimaCapturaEm,
            estado.UltimoFechamentoEm, shadow.Options.ColetaAutomatica,
            estado.UltimoCicloColetaEm, estado.ParadasUltimoCicloColeta,
            Math.Round(armazenamento.TamanhoBytes / 1024.0 / 1024.0, 3),
            shadow.Options.OrcamentoMb,
            totais.Capturadas, totais.SemPrevisao, totais.Fechadas, totais.SemDesfecho,
            totais.CoberturaPercentual,
            Minutos(totais.ErroMedioSegundos), Minutos(totais.ErroAbsolutoMedioSegundos),
            totais.Acerto2MinPercentual, totais.Acerto5MinPercentual,
            totais.SaltosAcima5MinPercentual,
            totais.PerdasIdentidade, totais.SegundosInvisivel,
            shadow.Options.ReguaHonesta, totais.ExpiradasClassificadas,
            totais.ExpiradasIdentidade, totais.ExpiradasSentido,
            totais.ExpiradasTerminal, totais.ExpiradasFimServico,
            totais.ExpiradasDesconhecida, totais.PerdasIdentidadeRecuperadas,
            totais.HistogramaPerdaIdentidade,
            totais.BordasHistogramaPerdaIdentidadeSegundos,
            PorHorizonte(celulas)
                .Where(r => OrdemHorizontes.Take(5).Contains(r.Chave))
                .Select(r => new ResumoHorizonteDto(r.Chave, r.Totais.Capturadas,
                    r.Totais.Fechadas, Minutos(r.Totais.ErroMedioSegundos),
                    Minutos(r.Totais.ErroAbsolutoMedioSegundos),
                    r.Totais.Acerto5MinPercentual))
                .ToArray(),
            PorLinha(celulas).Take(10)
                .Select(r => new ResumoLinhaDto(r.Chave, r.Totais.Capturadas,
                    r.Totais.Fechadas, r.Totais.CoberturaPercentual,
                    Minutos(r.Totais.ErroAbsolutoMedioSegundos)))
                .ToArray()));
    }

    /// <summary>Celulas gravadas, com filtro por linha, horizonte, tipo de dia e faixa.</summary>
    /// <param name="linha">Codigo da linha, ex.: 838.</param>
    /// <param name="horizonte">0-2, 2-5, 5-10, 10-20, 20+, sem_previsao ou identidade.</param>
    /// <param name="tipoDia">util, sabado ou domingo.</param>
    /// <param name="faixa">madrugada, pico_manha, manha, tarde, pico_tarde ou noite.</param>
    /// <param name="ct">Cancelamento da requisicao.</param>
    [HttpGet("celulas")]
    [ProducesResponseType<EtaShadowCelulasDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<EtaShadowCelulasDto>> Celulas(
        [FromQuery] string? linha, [FromQuery] string? horizonte,
        [FromQuery] string? tipoDia, [FromQuery] string? faixa, CancellationToken ct)
    {
        var celulas = await repository.ListarAsync(ct, Limpar(linha), Limpar(horizonte),
            Limpar(tipoDia), Limpar(faixa));
        return Ok(new EtaShadowCelulasDto(DateTimeOffset.UtcNow,
            new FiltrosDto(Limpar(linha), Limpar(horizonte), Limpar(tipoDia), Limpar(faixa)),
            celulas.Count, EtaShadowTotais.De(celulas),
            celulas.Select(CelulaDto.De).ToArray()));
    }

    /// <summary>Resumo de uma linha: totais, quebra por horizonte e celulas.</summary>
    /// <param name="codigoLinha">Codigo da linha, ex.: 838, 855 ou 884.</param>
    /// <param name="ct">Cancelamento da requisicao.</param>
    [HttpGet("linhas/{codigoLinha}")]
    [ProducesResponseType<EtaShadowLinhaDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<EtaShadowLinhaDto>> Linha(
        string codigoLinha, CancellationToken ct)
    {
        var celulas = await repository.ListarAsync(ct, codigoLinha.Trim());
        var estado = shadow.Estado();
        return Ok(new EtaShadowLinhaDto(DateTimeOffset.UtcNow, codigoLinha.Trim(),
            celulas.Count > 0, estado.Ativo, estado.Pendentes,
            shadow.Options.LinhasAmostradas.Contains(codigoLinha.Trim(),
                StringComparer.OrdinalIgnoreCase),
            EtaShadowTotais.De(celulas), PorHorizonte(celulas),
            celulas.Select(CelulaDto.De).ToArray()));
    }

    /// <summary>Agregados atuais em series prontas para grafico (foto, nao historico).</summary>
    /// <param name="linha">Filtra por linha, ex.: 838. Sem filtro, rede amostrada.</param>
    /// <param name="ct">Cancelamento da requisicao.</param>
    [HttpGet("grafico")]
    [ProducesResponseType<EtaShadowGraficoDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<EtaShadowGraficoDto>> Grafico(
        [FromQuery] string? linha, CancellationToken ct)
    {
        var celulas = await repository.ListarAsync(ct, Limpar(linha));
        var porHorizonte = PorHorizonte(celulas)
            .Where(r => OrdemHorizontes.Take(5).Contains(r.Chave)).ToArray();
        var porLinha = PorLinha(celulas)
            .Where(r => r.Totais.Fechadas > 0).Take(25).ToArray();
        return Ok(new EtaShadowGraficoDto(DateTimeOffset.UtcNow, Limpar(linha),
            "foto_atual_dos_agregados",
            new SerieGraficoDto("erro_absoluto_medio_minutos_por_horizonte",
                porHorizonte.Select(r => r.Chave).ToArray(),
                porHorizonte.Select(r => Minutos(r.Totais.ErroAbsolutoMedioSegundos)).ToArray()),
            new SerieGraficoDto("erro_medio_minutos_por_horizonte",
                porHorizonte.Select(r => r.Chave).ToArray(),
                porHorizonte.Select(r => Minutos(r.Totais.ErroMedioSegundos)).ToArray()),
            new SerieGraficoDto("acerto_2min_percentual_por_horizonte",
                porHorizonte.Select(r => r.Chave).ToArray(),
                porHorizonte.Select(r => r.Totais.Acerto2MinPercentual).ToArray()),
            new SerieGraficoDto("acerto_5min_percentual_por_horizonte",
                porHorizonte.Select(r => r.Chave).ToArray(),
                porHorizonte.Select(r => r.Totais.Acerto5MinPercentual).ToArray()),
            new SerieGraficoDto("erro_absoluto_medio_minutos_por_linha",
                porLinha.Select(r => r.Chave).ToArray(),
                porLinha.Select(r => Minutos(r.Totais.ErroAbsolutoMedioSegundos)).ToArray()),
            new SerieGraficoDto("cobertura_percentual_por_linha",
                porLinha.Select(r => r.Chave).ToArray(),
                porLinha.Select(r => r.Totais.CoberturaPercentual).ToArray())));
    }

    /// <summary>Serie temporal por hora no horario do Rio, com p90 aproximado.</summary>
    /// <param name="linha">Filtra por linha, ex.: 838. Sem filtro, soma as linhas.</param>
    /// <param name="horizonte">Filtra por horizonte, ex.: 5-10. Sem filtro, soma.</param>
    /// <param name="dias">Janela em dias, de 1 a 90. Padrao 7.</param>
    /// <param name="ct">Cancelamento da requisicao.</param>
    [HttpGet("serie")]
    [ProducesResponseType<EtaShadowSerieDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<EtaShadowSerieDto>> Serie(
        [FromQuery] string? linha, [FromQuery] string? horizonte,
        [FromQuery] int dias = 7, CancellationToken ct = default)
    {
        dias = Math.Clamp(dias, 1, 90);
        var desde = DateTimeOffset.UtcNow.AddDays(-dias);
        var pontos = await repository.ListarSerieAsync(desde, ct,
            Limpar(linha), Limpar(horizonte));
        var porHora = pontos.GroupBy(p => p.HoraInicioUtc)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var histograma = new long[EtaShadowSeriePonto.BordasHistograma.Length + 1];
                foreach (var ponto in g)
                    for (var i = 0; i < histograma.Length; i++)
                        histograma[i] += ponto.HistogramaErroAbsoluto[i];
                var capturadas = g.Sum(p => p.Capturadas);
                var semPrevisao = g.Sum(p => p.SemPrevisao);
                var fechadas = g.Sum(p => p.Fechadas);
                var semDesfecho = g.Sum(p => p.SemDesfecho);
                var perdas = g.Sum(p => p.PerdasIdentidade);
                var histogramaPerda = EtaShadowRegua.HistogramaVazio();
                foreach (var ponto in g)
                {
                    var parcial = EtaShadowRegua.Normalizar(ponto.HistogramaPerdaIdentidade);
                    for (var i = 0; i < histogramaPerda.Length; i++)
                        histogramaPerda[i] += parcial[i];
                }
                return new SerieHoraDto(
                    g.Key, capturadas, semPrevisao, fechadas, semDesfecho,
                    capturadas + semPrevisao > 0
                        ? Math.Round(100.0 * capturadas / (capturadas + semPrevisao), 2) : null,
                    fechadas + semDesfecho > 0
                        ? Math.Round(100.0 * semDesfecho / (fechadas + semDesfecho), 2) : null,
                    fechadas > 0 ? Math.Round(g.Sum(p => p.SomaErroSegundos) / fechadas / 60.0, 2) : null,
                    fechadas > 0 ? Math.Round(g.Sum(p => p.SomaErroAbsolutoSegundos) / fechadas / 60.0, 2) : null,
                    Minutos(EtaShadowSeriePonto.P90(histograma)),
                    fechadas > 0 ? Math.Round(100.0 * g.Sum(p => p.Acerto5Min) / fechadas, 2) : null,
                    g.Sum(p => p.SaltosAcima5Min), g.Sum(p => p.ComparacoesSalto),
                    g.Sum(p => p.AtualizacoesSemSentido), perdas,
                    Math.Round(g.Sum(p => p.SegundosInvisivel), 1),
                    g.Sum(p => p.ExpiradasIdentidade), g.Sum(p => p.ExpiradasSentido),
                    g.Sum(p => p.ExpiradasTerminal), g.Sum(p => p.ExpiradasFimServico),
                    g.Sum(p => p.ExpiradasDesconhecida), histogramaPerda.Sum(),
                    histogramaPerda,
                    // Balde recente ainda recebe fechamentos e expiracoes.
                    g.Key > DateTimeOffset.UtcNow.AddMinutes(
                        -(shadow.Options.HorizonteMaximoMinutos
                          + shadow.Options.ExpiracaoAposEstimativaMinutos)));
            })
            .ToArray();
        return Ok(new EtaShadowSerieDto(DateTimeOffset.UtcNow, Limpar(linha),
            Limpar(horizonte), dias, shadow.Options.ReguaHonesta,
            EtaShadowRegua.BordasPerdaIdentidadeSegundos, porHora));
    }

    private static double? Minutos(double? segundos) =>
        segundos.HasValue ? Math.Round(segundos.Value / 60.0, 2) : null;

    private static string? Limpar(string? valor) =>
        string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();

    private static IReadOnlyList<ResumoChaveDto> PorLinha(
        IReadOnlyList<EtaShadowCelula> celulas) => celulas
        .GroupBy(c => c.CodigoLinha)
        .OrderByDescending(g => g.Sum(c => c.Capturadas + c.SemPrevisao))
        .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
        .Select(g => new ResumoChaveDto(
            string.IsNullOrEmpty(g.Key) ? "(sem linha)" : g.Key,
            g.Count(), EtaShadowTotais.De(g)))
        .ToArray();

    private static readonly string[] OrdemHorizontes =
        ["0-2", "2-5", "5-10", "10-20", "20+", "sem_previsao", "identidade"];

    private static IReadOnlyList<ResumoChaveDto> PorHorizonte(
        IReadOnlyList<EtaShadowCelula> celulas) => celulas
        .GroupBy(c => c.Horizonte)
        .OrderBy(g =>
        {
            var indice = Array.IndexOf(OrdemHorizontes, g.Key);
            return indice < 0 ? OrdemHorizontes.Length : indice;
        })
        .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
        .Select(g => new ResumoChaveDto(g.Key, g.Count(), EtaShadowTotais.De(g)))
        .ToArray();
}

public sealed record EtaShadowVisaoGeralDto(
    DateTimeOffset GeradoEm, string? LinhaFiltrada, bool Ativo, bool ParadoPorTeto,
    int Pendentes, long DescartesOverflow, int OrcamentoMb, EstadoDto Estado,
    MemoriaDto Memoria, FlushDto Flush, ArmazenamentoDto Armazenamento,
    AmostragemDto Amostragem, ColetaAutomaticaDto ColetaAutomatica,
    EtaShadowTotais Totais,
    IReadOnlyList<ResumoChaveDto> PorLinha, IReadOnlyList<ResumoChaveDto> PorHorizonte,
    // Memoria do veiculo em sombra: contadores do processo, aditivo.
    MemoriaVeiculoDto? MemoriaVeiculo = null);

// Classificacao das perdas de identidade pela memoria em sombra. So
// observa: nenhum contador aqui muda Radar, ETA ou a coleta.
public sealed record MemoriaVeiculoDto(
    bool Ativo, bool Habilitado, bool ConfiguracaoValida, bool ItsComplementarEnabled,
    int Veiculos, int MaxVeiculos, long DescartesOverflow, long CiclosObservados,
    long Observacoes, long ForaDeOrdemIgnoradas, long SumiuDaFonte,
    long VoltouSemSentido, long VoltouOutroSentido, long ConflitosEntreFontes,
    long Recuperados, long EpisodiosExpirados, int Confirmados, int Herdados,
    DateTimeOffset? UltimoCicloEm)
{
    public static MemoriaVeiculoDto De(MemoriaVeiculoEstado e) => new(
        e.Ativo, e.Habilitado, e.ConfiguracaoValida, e.ItsComplementarEnabled,
        e.Veiculos, e.MaxVeiculos, e.DescartesOverflow, e.CiclosObservados,
        e.Observacoes, e.ForaDeOrdemIgnoradas, e.SumiuDaFonte,
        e.VoltouSemSentido, e.VoltouOutroSentido, e.ConflitosEntreFontes,
        e.Recuperados, e.EpisodiosExpirados, e.Confirmados, e.Herdados,
        e.UltimoCicloEm);
}

// Coleta automatica: worker consultando paradas em rotacao sozinho, sem
// depender de usuario abrindo parada no app.
public sealed record ColetaAutomaticaDto(
    bool Habilitada, int IntervaloSegundos, int MaxParadasPorCiclo,
    long CiclosDesdeInicio, long ParadasConsultadasDesdeInicio,
    long FalhasDesdeInicio, int ParadasUltimoCiclo,
    DateTimeOffset? UltimoCicloEm)
{
    public static ColetaAutomaticaDto De(EtaShadowEstadoProcesso e, EtaShadowOptions opcoes) => new(
        opcoes.ColetaAutomatica, opcoes.IntervaloColetaSegundos,
        opcoes.MaxParadasPorCiclo, e.ColetaCiclos, e.ColetaParadas,
        e.ColetaFalhas, e.ParadasUltimoCicloColeta, e.UltimoCicloColetaEm);
}

public sealed record EstadoDto(
    DateTimeOffset IniciadoEm, bool Ativo, bool Habilitado, bool ConfiguracaoValida,
    bool ParadoPorTeto, string? MotivoInativo, long CapturadasDesdeInicio,
    long SemPrevisaoDesdeInicio, long FechadasDesdeInicio, long SemDesfechoDesdeInicio,
    DateTimeOffset? UltimaCapturaEm, DateTimeOffset? UltimoFechamentoEm,
    DateTimeOffset? UltimaExpiracaoEm, DateTimeOffset? UltimaObservacaoIdentidadeEm,
    bool ReguaHonesta)
{
    public static EstadoDto De(EtaShadowEstadoProcesso e, EtaShadowOptions opcoes) => new(
        e.IniciadoEm, e.Ativo, e.Habilitado, e.ConfiguracaoValida, e.ParadoPorTeto,
        e.MotivoInativo, e.CapturadasProcesso, e.SemPrevisaoProcesso, e.FechadasProcesso,
        e.SemDesfechoProcesso, e.UltimaCapturaEm, e.UltimoFechamentoEm,
        e.UltimaExpiracaoEm, e.UltimaObservacaoIdentidadeEm, opcoes.ReguaHonesta);
}

public sealed record MemoriaDto(
    int Pendentes, int MaxPendentes, DateTimeOffset? PendenteMaisAntigaEm,
    DateTimeOffset? ProximaExpiracaoEm, int CelulasAguardandoFlush,
    int VeiculosIdentidade, int MaxVeiculosIdentidade, long DescartesOverflow)
{
    public static MemoriaDto De(EtaShadowEstadoProcesso e) => new(
        e.Pendentes, e.MaxPendentes, e.PendenteMaisAntigaEm, e.ProximaExpiracaoEm,
        e.CelulasEmMemoria, e.VeiculosIdentidade, e.MaxVeiculosIdentidade,
        e.DescartesOverflow);
}

public sealed record FlushDto(
    int IntervaloSegundos, DateTimeOffset? UltimoFlushEm, int UltimoFlushCelulas,
    long TotalFlushes, DateTimeOffset? ProximoFlushEstimadoEm,
    DateTimeOffset? UltimoErroEm, string? UltimoErroTipo)
{
    public static FlushDto De(EtaShadowEstadoProcesso e, EtaShadowOptions opcoes) => new(
        opcoes.FlushSegundos, e.UltimoFlushEm, e.UltimoFlushCelulas, e.TotalFlushes,
        (e.UltimoFlushEm ?? e.IniciadoEm).AddSeconds(opcoes.FlushSegundos),
        e.UltimoErroFlushEm, e.UltimoErroFlushTipo);
}

public sealed record ArmazenamentoDto(
    long TamanhoBytes, double TamanhoMb, int OrcamentoMb, double PercentualOrcamento,
    long TotalCelulas, DateTimeOffset? UltimaAtualizacaoEm)
{
    public static ArmazenamentoDto De(EtaShadowArmazenamento a, int orcamentoMb) => new(
        a.TamanhoBytes, Math.Round(a.TamanhoBytes / 1024.0 / 1024.0, 3), orcamentoMb,
        orcamentoMb > 0
            ? Math.Round(100.0 * a.TamanhoBytes / (orcamentoMb * 1024.0 * 1024.0), 4) : 0,
        a.TotalCelulas, a.UltimaAtualizacaoEm);
}

public sealed record AmostragemDto(
    string[] LinhasSempreAmostradas, int AmostraOutrasLinhasPercentual,
    int IntervaloCapturaSegundos, int HorizonteMaximoMinutos, bool ReguaHonesta);

public sealed record ResumoChaveDto(string Chave, int Celulas, EtaShadowTotais Totais);

// Foto curta para acompanhar sem abrir a visao geral inteira: coleta viva,
// erro e acertos no geral e por horizonte, linhas com mais amostra.
public sealed record EtaShadowResumoDto(
    DateTimeOffset GeradoEm, string? LinhaFiltrada, bool Ativo, string? MotivoInativo,
    int Pendentes, DateTimeOffset? UltimoFlushEm, DateTimeOffset? UltimaCapturaEm,
    DateTimeOffset? UltimoFechamentoEm, bool ColetaAutomatica,
    DateTimeOffset? UltimoCicloColetaEm, int ParadasUltimoCicloColeta,
    double TamanhoMb, int OrcamentoMb,
    long Capturadas, long SemPrevisao, long Fechadas, long SemDesfecho,
    double? CoberturaPercentual, double? ErroMedioMinutos,
    double? ErroAbsolutoMedioMinutos, double? Acerto2MinPercentual,
    double? Acerto5MinPercentual, double? SaltosAcima5MinPercentual,
    long PerdasIdentidade, double SegundosInvisivel,
    bool ReguaHonesta, long ExpiradasClassificadas, long ExpiradasIdentidade,
    long ExpiradasSentido, long ExpiradasTerminal, long ExpiradasFimServico,
    long ExpiradasDesconhecida, long PerdasIdentidadeRecuperadas,
    long[]? HistogramaPerdaIdentidade,
    double[]? BordasHistogramaPerdaIdentidadeSegundos,
    IReadOnlyList<ResumoHorizonteDto> PorHorizonte,
    IReadOnlyList<ResumoLinhaDto> LinhasComMaisAmostra);

public sealed record ResumoHorizonteDto(
    string Horizonte, long Capturadas, long Fechadas, double? ErroMedioMinutos,
    double? ErroAbsolutoMedioMinutos, double? Acerto5MinPercentual);

public sealed record ResumoLinhaDto(
    string CodigoLinha, long Capturadas, long Fechadas, double? CoberturaPercentual,
    double? ErroAbsolutoMedioMinutos);

public sealed record FiltrosDto(string? Linha, string? Horizonte, string? TipoDia, string? Faixa);

public sealed record EtaShadowCelulasDto(
    DateTimeOffset GeradoEm, FiltrosDto Filtros, int TotalCelulas,
    EtaShadowTotais Totais, IReadOnlyList<CelulaDto> Celulas);

public sealed record EtaShadowLinhaDto(
    DateTimeOffset GeradoEm, string CodigoLinha, bool TemDados, bool Ativo,
    int Pendentes, bool SempreAmostrada, EtaShadowTotais Totais,
    IReadOnlyList<ResumoChaveDto> PorHorizonte, IReadOnlyList<CelulaDto> Celulas);

public sealed record CelulaDto(
    string Metodo, string CodigoLinha, string Horizonte, string TipoDia, string Faixa,
    long Capturadas, long SemPrevisao, long Fechadas, long SemDesfecho,
    double? CoberturaPercentual, double? ErroMedioSegundos, double? ErroMedioMinutos,
    double? ErroAbsolutoMedioSegundos, double? ErroAbsolutoMedioMinutos,
    double? RmseSegundos, long Acerto1Min, long Acerto2Min, long Acerto5Min,
    double? Acerto1MinPercentual, double? Acerto2MinPercentual,
    double? Acerto5MinPercentual, long DentroIntervaloIncerteza,
    long SaltosAcima3Min, long SaltosAcima5Min, long ComparacoesSalto,
    double? SaltosAcima5MinPercentual, long AtualizacoesSemSentido,
    long PerdasIdentidade, double SegundosInvisivel,
    long ExpiradasIdentidade, long ExpiradasSentido, long ExpiradasTerminal,
    long ExpiradasFimServico, long ExpiradasDesconhecida,
    long[] HistogramaPerdaIdentidade)
{
    public static CelulaDto De(EtaShadowCelula c)
    {
        var totais = EtaShadowTotais.De([c]);
        static double? Minutos(double? segundos) =>
            segundos.HasValue ? Math.Round(segundos.Value / 60.0, 2) : null;
        return new CelulaDto(c.Metodo, c.CodigoLinha, c.Horizonte, c.TipoDia, c.Faixa,
            c.Capturadas, c.SemPrevisao, c.Fechadas, c.SemDesfecho,
            totais.CoberturaPercentual, totais.ErroMedioSegundos,
            Minutos(totais.ErroMedioSegundos), totais.ErroAbsolutoMedioSegundos,
            Minutos(totais.ErroAbsolutoMedioSegundos), totais.RmseSegundos,
            c.Acerto1Min, c.Acerto2Min, c.Acerto5Min, totais.Acerto1MinPercentual,
            totais.Acerto2MinPercentual, totais.Acerto5MinPercentual,
            c.DentroIntervaloIncerteza, c.SaltosAcima3Min, c.SaltosAcima5Min,
            c.ComparacoesSalto, totais.SaltosAcima5MinPercentual,
            c.AtualizacoesSemSentido, c.PerdasIdentidade, c.SegundosInvisivel,
            c.ExpiradasIdentidade, c.ExpiradasSentido, c.ExpiradasTerminal,
            c.ExpiradasFimServico, c.ExpiradasDesconhecida,
            EtaShadowRegua.Normalizar(c.HistogramaPerdaIdentidade));
    }
}

public sealed record SerieGraficoDto(
    string Nome, IReadOnlyList<string> Rotulos, IReadOnlyList<double?> Valores);

public sealed record EtaShadowGraficoDto(
    DateTimeOffset GeradoEm, string? LinhaFiltrada, string Tipo,
    SerieGraficoDto ErroAbsolutoPorHorizonte, SerieGraficoDto ErroMedioPorHorizonte,
    SerieGraficoDto Acerto2MinPorHorizonte, SerieGraficoDto Acerto5MinPorHorizonte,
    SerieGraficoDto ErroAbsolutoPorLinha, SerieGraficoDto CoberturaPorLinha);


public sealed record SerieHoraDto(
    DateTimeOffset HoraInicioUtc, long Capturadas, long SemPrevisao,
    long Fechadas, long SemDesfecho, double? CoberturaPercentual,
    double? TaxaSemDesfechoPercentual, double? ErroMedioMinutos,
    double? ErroAbsolutoMedioMinutos, double? P90ErroAbsolutoMinutos,
    double? Acerto5MinPercentual, long SaltosAcima5Min, long ComparacoesSalto,
    long AtualizacoesSemSentido, long PerdasIdentidade, double SegundosInvisivel,
    long ExpiradasIdentidade, long ExpiradasSentido, long ExpiradasTerminal,
    long ExpiradasFimServico, long ExpiradasDesconhecida,
    long PerdasIdentidadeRecuperadas, long[] HistogramaPerdaIdentidade,
    bool Parcial);

public sealed record EtaShadowSerieDto(
    DateTimeOffset GeradoEm, string? LinhaFiltrada, string? HorizonteFiltrado,
    int Dias, bool ReguaHonesta,
    double[] BordasHistogramaPerdaIdentidadeSegundos,
    IReadOnlyList<SerieHoraDto> Pontos);
