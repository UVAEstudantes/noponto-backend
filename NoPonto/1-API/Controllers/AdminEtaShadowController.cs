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
    MemoriaVeiculoShadowService? memoriaVeiculo = null,
    TrechosEtaService? trechos = null,
    ItsDirecionadaShadowService? itsDirecionada = null,
    ColetaAgregadosService? coletaAgregados = null,
    ColetaAgregadosRepository? coletaAgregadosRepository = null) : ControllerBase
{
    /// <summary>Visao geral do shadow: estado, memoria, flush, disco e totais.</summary>
    /// <param name="linha">Filtra totais e resumos por linha, ex.: 838.</param>
    /// <param name="ct">Cancelamento da requisicao.</param>
    /// <param name="coletaDias">Dias do resumo de agregados da coleta (1 a 90).</param>
    [HttpGet]
    [ProducesResponseType<EtaShadowVisaoGeralDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<EtaShadowVisaoGeralDto>> VisaoGeral(
        [FromQuery] string? linha, CancellationToken ct,
        [FromQuery] int coletaDias = 7)
    {
        var celulas = await repository.ListarAsync(ct, Limpar(linha));
        var armazenamento = await repository.ArmazenamentoAsync(ct);
        var estado = shadow.Estado();
        var celulasCandidato = await repository.ListarAsync(ct, Limpar(linha),
            metodo: "candidato_trechos");
        var celulasVies = await repository.ListarAsync(ct, Limpar(linha),
            metodo: "vies_longe");
        var candidatoDia = await repository.ListarCandidatoDiaAsync(
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-90)), ct, Limpar(linha));
        var trechosArmazenamento = await repository.TrechosArmazenamentoAsync(ct);
        var (coleta, acumuladoFontes) = await ColetaAgregadosDtoAsync(coletaDias, ct);
        var agora = DateTimeOffset.UtcNow;
        var memoriaDto = memoriaVeiculo is null ? null
            : MemoriaVeiculoDto.De(memoriaVeiculo.Estado(agora));
        var itsDto = itsDirecionada is null ? null
            : ItsDirecionadaDto.De(itsDirecionada.Estado(agora));
        var janelas = ContinuidadeJanelasDto.De(
            estado.IniciadoEm, memoriaDto, itsDto, acumuladoFontes,
            coleta?.UltimoFlushEm);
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
            memoriaDto,
            CandidatoDto.De(shadow.Options, celulasCandidato, celulasVies, candidatoDia),
            TrechosDto.De(shadow.Options, estado.ParadoPorTeto,
                trechosArmazenamento, trechos?.Estado()),
            itsDto,
            coleta, janelas));
    }

    // Agregados persistidos da coleta: estado do flush + resumo somado do
    // periodo. Falha de leitura (ex.: migration ainda nao aplicada) vira
    // erroLeitura no DTO, nunca derruba a visao geral inteira.
    private async Task<(ColetaAgregadosDto? Dto,
        IReadOnlyList<ColetaFonteResumo> AcumuladoFontes)>
        ColetaAgregadosDtoAsync(int coletaDias, CancellationToken ct)
    {
        if (coletaAgregados is null) return (null, []);
        var dias = Math.Clamp(coletaDias, 1, 90);
        var estado = coletaAgregados.Estado();
        try
        {
            IReadOnlyList<ColetaFonteResumo> fontes =
                coletaAgregadosRepository is null
                ? []
                : await coletaAgregadosRepository.ResumoAsync(
                    DateTimeOffset.UtcNow.AddDays(-dias), ct);
            var armazenamento = coletaAgregadosRepository is null
                ? null
                : await coletaAgregadosRepository.ArmazenamentoAsync(ct);
            // Acumulado da janela e a soma de toda a retencao, nao so do
            // recorte de coletaDias do resumo acima.
            IReadOnlyList<ColetaFonteResumo> acumuladoFontes =
                coletaAgregadosRepository is null ? []
                : dias >= estado.RetencaoDias ? fontes
                : await coletaAgregadosRepository.ResumoAsync(
                    DateTimeOffset.UtcNow.AddDays(-estado.RetencaoDias), ct);
            return (new ColetaAgregadosDto(
                estado.Habilitado, estado.ConfiguracaoValida,
                estado.FlushSegundos, estado.RetencaoDias,
                estado.UltimoFlushEm, estado.TotalFlushes,
                estado.UltimoErroEm, estado.UltimoErroTipo,
                armazenamento?.Linhas ?? 0, armazenamento?.TamanhoBytes ?? 0,
                dias,
                fontes.Select(f => new ColetaFonteResumoDto(
                    f.Fonte, f.HorasComColeta, f.PrimeiraHoraUtc,
                    f.UltimaHoraUtc, f.Contadores, f.MedidoresMaximos))
                    .ToArray()), acumuladoFontes);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return (new ColetaAgregadosDto(
                estado.Habilitado, estado.ConfiguracaoValida,
                estado.FlushSegundos, estado.RetencaoDias,
                estado.UltimoFlushEm, estado.TotalFlushes,
                estado.UltimoErroEm, estado.UltimoErroTipo,
                0, 0, dias, [], ex.GetType().Name), []);
        }
    }

    /// <summary>Comparacao pareada atual x candidato x hibrido nas mesmas previsoes.</summary>
    /// <param name="dias">Janela em dias (1 a 90).</param>
    /// <param name="linha">Filtra por linha piloto, ex.: 884.</param>
    /// <param name="ct">Cancelamento da requisicao.</param>
    [HttpGet("pareado")]
    [ProducesResponseType<EtaPareadoDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<EtaPareadoDto>> Pareado(
        [FromQuery] int dias, [FromQuery] string? linha, CancellationToken ct)
    {
        var janela = Math.Clamp(dias <= 0 ? 7 : dias, 1, 90);
        var hojeRio = EtaShadowService.DiaRioDe(DateTimeOffset.UtcNow);
        var desde = hojeRio.AddDays(-(janela - 1));
        var pontos = await repository.ListarPareadoAsync(desde, ct, Limpar(linha));
        return Ok(EtaPareadoDto.De(
            shadow.Options.CandidatoTrechos && shadow.Options.ComparacaoPareada,
            janela, desde, Limpar(linha), pontos));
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
    /// <param name="metodo">atual (padrao), candidato_trechos ou vies_longe.</param>
    /// <param name="ct">Cancelamento da requisicao.</param>
    [HttpGet("celulas")]
    [ProducesResponseType<EtaShadowCelulasDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<EtaShadowCelulasDto>> Celulas(
        [FromQuery] string? linha, [FromQuery] string? horizonte,
        [FromQuery] string? tipoDia, [FromQuery] string? faixa,
        [FromQuery] string? metodo, CancellationToken ct)
    {
        var metodoLimpo = Limpar(metodo) is "candidato_trechos" or "vies_longe"
            ? Limpar(metodo)! : "atual";
        var celulas = await repository.ListarAsync(ct, Limpar(linha), Limpar(horizonte),
            Limpar(tipoDia), Limpar(faixa), metodoLimpo);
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

    // Teto de celulas da leitura de trechos: linha piloto tem ~100 trechos
    // x 3 tipos de dia x 6 faixas, bem abaixo disso. O teto existe para a
    // resposta nunca crescer sem limite no servidor caseiro.
    internal const int MaxCelulasTrechos = 5000;

    /// <summary>Tempo medio de trecho entre paradas de um sentido, para o mapa.</summary>
    /// <param name="linha">Codigo da linha, ex.: 838.</param>
    /// <param name="sentidoId">Sentido da linha, como em /admin/estrutura.</param>
    /// <param name="padraoVersaoId">Versao do padrao do sentido.</param>
    /// <param name="ct">Cancelamento da requisicao.</param>
    [HttpGet("trechos")]
    [ProducesResponseType<EtaShadowTrechosMapaDto>(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<EtaShadowTrechosMapaDto>> Trechos(
        [FromQuery] string? linha, [FromQuery] string? sentidoId,
        [FromQuery] string? padraoVersaoId, CancellationToken ct)
    {
        var codigo = Limpar(linha);
        if (codigo is null || codigo.Length > 20)
            return BadRequest(new
            {
                mensagem = "linha e obrigatoria e deve ter no maximo 20 caracteres, ex.: linha=838."
            });
        if (!Guid.TryParse(sentidoId, out var sentido) || sentido == Guid.Empty)
            return BadRequest(new
            {
                mensagem = "sentidoId e obrigatorio e deve ser um guid valido."
            });
        if (!Guid.TryParse(padraoVersaoId, out var versao) || versao == Guid.Empty)
            return BadRequest(new
            {
                mensagem = "padraoVersaoId e obrigatorio e deve ser um guid valido."
            });

        // Uma chamada devolve todas as celulas tipo de dia x faixa do
        // sentido; trecho sem observacao simplesmente nao vem. Pede teto
        // + 1 para dizer se a resposta truncou em vez de cortar em silencio.
        var celulas = await repository.ListarTrechosDoSentidoAsync(
            codigo, sentido, versao, MaxCelulasTrechos + 1, ct);
        var truncado = celulas.Count > MaxCelulasTrechos;
        var trechos = OrdenarTrechos(celulas.Take(MaxCelulasTrechos)
            .Select(TrechoMapaDto.De).ToArray());
        var estado = shadow.Estado();
        var (ativo, habilitado, motivo) = EstadoCapturaTrechos(
            shadow.Options, estado);
        return Ok(new EtaShadowTrechosMapaDto(
            DateTimeOffset.UtcNow, ativo, habilitado, motivo,
            codigo, sentido, versao, trechos.Count, truncado, trechos));
    }

    // Ativo e a captura de trechos rodando agora; habilitado e so a flag.
    // O motivo nomeia a primeira causa: flag de trechos desligada nao
    // aparece no estado geral do shadow, entao entra aqui.
    internal static (bool Ativo, bool Habilitado, string? MotivoInativo)
        EstadoCapturaTrechos(EtaShadowOptions opcoes, EtaShadowEstadoProcesso estado)
    {
        var habilitado = opcoes.CapturaTrechos;
        var ativo = habilitado && estado.Ativo;
        var motivo = ativo ? null
            : !habilitado ? "captura_trechos_desligada"
            : estado.MotivoInativo ?? "inativo";
        return (ativo, habilitado, motivo);
    }

    private static readonly string[] OrdemTiposDia = ["util", "sabado", "domingo"];
    private static readonly string[] OrdemFaixas =
        ["madrugada", "pico_manha", "manha", "tarde", "pico_tarde", "noite"];

    // Ordem do itinerario primeiro (sem ordem conhecida vai para o fim),
    // depois tipo de dia e faixa na ordem do dia. A consulta ja ordena
    // assim para o corte no teto ser deterministico; repetir aqui mantem
    // o contrato mesmo se a consulta mudar.
    internal static IReadOnlyList<TrechoMapaDto> OrdenarTrechos(
        IReadOnlyList<TrechoMapaDto> trechos)
    {
        static int Indice(string[] ordem, string valor)
        {
            var indice = Array.IndexOf(ordem, valor);
            return indice < 0 ? ordem.Length : indice;
        }
        return trechos
            .OrderBy(t => t.OrdemOrigem ?? int.MaxValue)
            .ThenBy(t => t.OrdemDestino ?? int.MaxValue)
            .ThenBy(t => Indice(OrdemTiposDia, t.TipoDia))
            .ThenBy(t => Indice(OrdemFaixas, t.Faixa))
            .ThenBy(t => t.OcorrenciaOrigemId)
            .ThenBy(t => t.OcorrenciaDestinoId)
            .ToArray();
    }

    private static double? Minutos(double? segundos) =>
        segundos.HasValue ? Math.Round(segundos.Value / 60.0, 2) : null;

    private static string? Limpar(string? valor) =>
        string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();

    internal static IReadOnlyList<ResumoChaveDto> PorLinhaPublico(
        IReadOnlyList<EtaShadowCelula> celulas) => PorLinha(celulas);

    internal static IReadOnlyList<ResumoChaveDto> PorHorizontePublico(
        IReadOnlyList<EtaShadowCelula> celulas) => PorHorizonte(celulas);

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
    MemoriaVeiculoDto? MemoriaVeiculo = null,
    // Candidato de ETA por trechos e tabela de trechos, aditivos. Sempre
    // presentes, com habilitado=false enquanto as flags estiverem desligadas.
    CandidatoDto? Candidato = null,
    TrechosDto? Trechos = null,
    // ITS direcionada em sombra: contadores do processo, aditivo.
    ItsDirecionadaDto? ItsDirecionada = null,
    // Agregados persistidos da coleta de continuidade/ITS (uma linha por
    // hora/fonte, flush de 1 minuto): resumo somado do periodo pedido em
    // coletaDias, aditivo. Sobrevive a restart, ao contrario dos
    // contadores do processo acima.
    ColetaAgregadosDto? ColetaAgregados = null,
    // Janelas da coleta no contrato do painel: processo atual (desde a
    // subida da API, zera no restart) x acumulado persistido (soma de
    // todos os processos na retencao). Dentro de cada janela valem os
    // mesmos nomes de campo dos DTOs atuais; acumulado nulo enquanto a
    // persistencia nao tiver gravado nada.
    ContinuidadeJanelasDto? ContinuidadeJanelas = null);

public sealed record ColetaAgregadosDto(
    bool Habilitado, bool ConfiguracaoValida, int FlushSegundos,
    int RetencaoDias, DateTimeOffset? UltimoFlushEm, long TotalFlushes,
    DateTimeOffset? UltimoErroEm, string? UltimoErroTipo,
    long Linhas, long TamanhoBytes, int DiasResumo,
    IReadOnlyList<ColetaFonteResumoDto> Fontes, string? ErroLeitura = null);

public sealed record ColetaFonteResumoDto(
    string Fonte, int HorasComColeta,
    DateTimeOffset? PrimeiraHoraUtc, DateTimeOffset? UltimaHoraUtc,
    IReadOnlyDictionary<string, long> Contadores,
    IReadOnlyDictionary<string, long> MedidoresMaximos);
public sealed record ContinuidadeJanelasDto(
    ContinuidadeJanelaProcessoDto Processo,
    ContinuidadeJanelaAcumuladoDto? Acumulado)
{
    public static ContinuidadeJanelasDto De(DateTimeOffset processoInicioEm,
        MemoriaVeiculoDto? memoriaProcesso, ItsDirecionadaDto? itsProcesso,
        IReadOnlyList<ColetaFonteResumo> acumuladoFontes,
        DateTimeOffset? ultimoFlushEm)
    {
        var processo = new ContinuidadeJanelaProcessoDto(
            processoInicioEm, memoriaProcesso, itsProcesso);
        if (acumuladoFontes.Count == 0)
            return new ContinuidadeJanelasDto(processo, null);
        var continuidade = acumuladoFontes.FirstOrDefault(
            f => f.Fonte == ColetaFontes.Continuidade);
        var its = acumuladoFontes.FirstOrDefault(
            f => f.Fonte == ColetaFontes.ItsDirecionada);
        var desdeEm = acumuladoFontes
            .Select(f => f.PrimeiraHoraUtc).Where(x => x is not null).Min();
        var atualizadoEm = acumuladoFontes
            .Select(f => f.UltimaHoraUtc).Where(x => x is not null).Max();
        return new ContinuidadeJanelasDto(processo,
            new ContinuidadeJanelaAcumuladoDto(
                desdeEm, atualizadoEm, ultimoFlushEm,
                continuidade is null ? null
                    : MemoriaAcumulada(continuidade.Contadores,
                        memoriaProcesso, atualizadoEm),
                its is null ? null
                    : ItsAcumulada(its.Contadores, itsProcesso, atualizadoEm)));
    }

    private static long Valor(IReadOnlyDictionary<string, long> contadores,
        string chave) => contadores.GetValueOrDefault(chave);

    // Campo instantaneo nao acumula: veiculos/confirmados/herdados/
    // presenca/ausentes vao zerados no acumulado, o retrato de agora e
    // so da janela do processo.
    private static MemoriaVeiculoDto MemoriaAcumulada(
        IReadOnlyDictionary<string, long> c, MemoriaVeiculoDto? processo,
        DateTimeOffset? atualizadoEm) => new(
        processo?.Ativo ?? false, processo?.Habilitado ?? false,
        processo?.ConfiguracaoValida ?? true,
        processo?.ItsComplementarEnabled ?? false,
        0, processo?.MaxVeiculos ?? 0,
        Valor(c, "descartes_overflow"), Valor(c, "ciclos_observados"),
        Valor(c, "observacoes"), Valor(c, "fora_de_ordem_ignoradas"),
        Valor(c, "sumiu_da_fonte"), Valor(c, "voltou_sem_sentido"),
        Valor(c, "voltou_outro_sentido"), Valor(c, "conflitos_entre_fontes"),
        Valor(c, "recuperados"), Valor(c, "episodios_expirados"),
        0, 0, atualizadoEm,
        new ContinuidadeFunilDto(
            Valor(c, "funil_entrada_bruta"), Valor(c, "funil_apos_dedupe"),
            Valor(c, "funil_gps_velho"), Valor(c, "funil_timestamp_ignorado"),
            Valor(c, "funil_sem_enriquecimento"),
            Valor(c, "funil_enriquecido_com_sentido"),
            Valor(c, "funil_enriquecido_sem_sentido")),
        Valor(c, "presenca_bruta_observacoes"), 0,
        Valor(c, "presenca_bruta_overflow"),
        Valor(c, "presenca_bruta_expirados"),
        0, 0, 0, 0,
        Valor(c, "terminal_candidatos"),
        Valor(c, "terminal_retornos_outro_sentido"),
        Valor(c, "heranca_simulada_180s"), Valor(c, "heranca_acertou"),
        Valor(c, "heranca_divergiu"), Valor(c, "heranca_sem_retorno"),
        TerminalPermanencia: TerminalPermanenciaDto.Criar(
            Valor(c, "terminal_permanencia_ate_60s"),
            Valor(c, "terminal_permanencia_61_180s"),
            Valor(c, "terminal_permanencia_181_300s"),
            Valor(c, "terminal_permanencia_301_600s"),
            Valor(c, "terminal_permanencia_acima_600s"),
            Valor(c, "terminal_permanencia_soma_segundos"),
            Valor(c, "terminal_saiu_mesmo_sentido"),
            Valor(c, "terminal_expirados"), 0));

    private static ItsDirecionadaDto ItsAcumulada(
        IReadOnlyDictionary<string, long> c, ItsDirecionadaDto? processo,
        DateTimeOffset? atualizadoEm) => new(
        processo?.Ativo ?? false, processo?.Habilitado ?? false,
        processo?.ConfiguracaoValida ?? true,
        processo?.PausadoFallback ?? false,
        Valor(c, "ciclos_observados"), Valor(c, "ciclos_pausados_fallback"),
        0, 0, 0, 0, 0,
        Valor(c, "descartes_overflow"),
        Valor(c, "consultas_http"), Valor(c, "consultas_episodio"),
        Valor(c, "consultas_controle"),
        Valor(c, "consultas_minuto_anterior"),
        Valor(c, "consultas_fallback_minuto_2"),
        0, Valor(c, "rodadas_sem_orcamento"),
        Valor(c, "nao_achado_episodio"), Valor(c, "nao_achado_controle"),
        Valor(c, "provider_incompleto"), Valor(c, "provider_pending"),
        Valor(c, "falhas_http"), Valor(c, "falhas_timeout"),
        Valor(c, "falhas_429"),
        Valor(c, "registros_brutos"), Valor(c, "registros_apos_dedupe"),
        Valor(c, "duplicados_descartados"),
        Valor(c, "registros_outro_veiculo"), Valor(c, "registros_invalidos"),
        Valor(c, "posicao_fornecedor_zirix"),
        Valor(c, "posicao_fornecedor_conecta"),
        Valor(c, "posicao_fornecedor_outro"),
        Valor(c, "sentido_zirix_presente"), Valor(c, "sentido_zirix_ausente"),
        Valor(c, "route_conecta_presente"), Valor(c, "trip_conecta_ignorado"),
        Valor(c, "servico_sn884_mapeado"), Valor(c, "servico_divergente"),
        Valor(c, "gps_util"), Valor(c, "gps_velho"), Valor(c, "gps_futuro"),
        Valor(c, "gps_incoerente"),
        Valor(c, "achado_nao_confirmado"), Valor(c, "achado_inutil"),
        Valor(c, "ponte_correta"), Valor(c, "ponte_errada"),
        Valor(c, "ponte_errada_linha"), Valor(c, "ponte_errada_sentido"),
        Valor(c, "ponte_errada_progresso"),
        Valor(c, "ponte_errada_distancia"), Valor(c, "ponte_sem_retorno"),
        Valor(c, "controle_id_achado"), Valor(c, "controle_gps_util"),
        Valor(c, "controle_distancia_ate_100m"),
        Valor(c, "controle_distancia_101_300m"),
        Valor(c, "controle_distancia_301_1000m"),
        Valor(c, "controle_distancia_acima_1000m"),
        Valor(c, "controle_distancia_soma_metros"),
        Valor(c, "controle_atraso_ate_30s"),
        Valor(c, "controle_atraso_31_90s"),
        Valor(c, "controle_atraso_acima_90s"),
        Valor(c, "controle_atraso_soma_segundos"),
        Valor(c, "controle_sentido_confere"),
        Valor(c, "controle_sentido_divergue"),
        Valor(c, "controle_sentido_ausente"),
        atualizadoEm, atualizadoEm,
        EstratosAcumulados(c), ProvidersAcumulados(c),
        PonteSegura: ItsPonteSeguraDto.Criar(
            Valor(c, "ponte_segura_avaliadas"), Valor(c, "ponte_segura"),
            Valor(c, "ponte_segura_recusada_linha"),
            Valor(c, "ponte_segura_recusada_sentido"),
            Valor(c, "ponte_segura_recusada_progresso"),
            Valor(c, "ponte_segura_recusada_gps"),
            // Pendente no acumulado e derivado em Criar (entradas menos
            // desfechos): zerar quebrava a conta entradas = desfechos +
            // pendentes e fazia o acumulado parecer nao acumular.
            0, Valor(c, "ponte_segura_correta"),
            Valor(c, "ponte_segura_errada"),
            Valor(c, "ponte_segura_errada_linha"),
            Valor(c, "ponte_segura_errada_sentido"),
            Valor(c, "ponte_segura_errada_progresso"),
            Valor(c, "ponte_segura_errada_distancia"),
            Valor(c, "ponte_segura_sem_retorno")),
        PonteEstratos: ItsPonteEstratosContadores.DeContadores(c)
            .Select(ItsPonteEstratoDto.De).ToArray(),
        PonteCongelada: ItsPonteCongeladaDto.Criar(
            Valor(c, "ponte_congelada_avaliadas"),
            Valor(c, "ponte_congelada"),
            Valor(c, "ponte_congelada_recusada_ausencia"),
            Valor(c, "ponte_congelada_recusada_linha"),
            Valor(c, "ponte_congelada_recusada_sentido"),
            Valor(c, "ponte_congelada_recusada_progresso"),
            Valor(c, "ponte_congelada_recusada_gps"),
            Valor(c, "ponte_congelada_correta"),
            Valor(c, "ponte_congelada_errada"),
            Valor(c, "ponte_congelada_errada_linha"),
            Valor(c, "ponte_congelada_errada_sentido"),
            Valor(c, "ponte_congelada_errada_progresso"),
            Valor(c, "ponte_congelada_errada_distancia"),
            Valor(c, "ponte_congelada_sem_retorno")));

    private static IReadOnlyList<ItsDirecionadaEstratoDto> EstratosAcumulados(
        IReadOnlyDictionary<string, long> c)
    {
        var estratos = new List<ItsDirecionadaEstratoDto>();
        foreach (var tipo in new[] { "sumiu", "sem_sentido" })
        foreach (var (chave, faixa) in new[]
            { ("61_120", "61-120"), ("121_300", "121-300"),
              ("acima_300", ">300") })
        {
            var elegiveis = Valor(c, $"estrato_{tipo}_{chave}_elegiveis");
            var consultados = Valor(c, $"estrato_{tipo}_{chave}_consultados");
            if (elegiveis > 0 || consultados > 0)
                estratos.Add(new ItsDirecionadaEstratoDto(
                    tipo, faixa, elegiveis, consultados));
        }
        return estratos;
    }

    private static IReadOnlyDictionary<string, long> ProvidersAcumulados(
        IReadOnlyDictionary<string, long> c) => c
        .Where(x => x.Key.StartsWith("provider_", StringComparison.Ordinal))
        .ToDictionary(
            x =>
            {
                // Chave gravada sanitizada (zirix_ok); volta a
                // provider=status como no DTO do processo.
                var resto = x.Key["provider_".Length..];
                var corte = resto.IndexOf('_');
                return corte < 0 ? resto
                    : $"{resto[..corte]}={resto[(corte + 1)..]}";
            },
            x => x.Value, StringComparer.OrdinalIgnoreCase);
}

public sealed record ContinuidadeJanelaProcessoDto(
    DateTimeOffset InicioEm,
    MemoriaVeiculoDto? MemoriaVeiculo,
    ItsDirecionadaDto? ItsDirecionada);

public sealed record ContinuidadeJanelaAcumuladoDto(
    DateTimeOffset? DesdeEm, DateTimeOffset? AtualizadoEm,
    DateTimeOffset? UltimoFlushEm,
    MemoriaVeiculoDto? MemoriaVeiculo,
    ItsDirecionadaDto? ItsDirecionada);


// Classificacao das perdas de identidade pela memoria em sombra. So
// observa: nenhum contador aqui muda Radar, ETA ou a coleta.
public sealed record MemoriaVeiculoDto(
    bool Ativo, bool Habilitado, bool ConfiguracaoValida, bool ItsComplementarEnabled,
    int Veiculos, int MaxVeiculos, long DescartesOverflow, long CiclosObservados,
    long Observacoes, long ForaDeOrdemIgnoradas, long SumiuDaFonte,
    long VoltouSemSentido, long VoltouOutroSentido, long ConflitosEntreFontes,
    long Recuperados, long EpisodiosExpirados, int Confirmados, int Herdados,
    DateTimeOffset? UltimoCicloEm, ContinuidadeFunilDto? Funil = null,
    long PresencaBrutaObservacoes = 0, int PresencaBrutaVeiculos = 0,
    long PresencaBrutaOverflow = 0, long PresencaBrutaExpirados = 0,
    int AusentesAte60s = 0, int Ausentes61a120s = 0,
    int Ausentes121a300s = 0, int AusentesAcima300s = 0,
    long TerminalCandidatos = 0, long TerminalRetornosOutroSentido = 0,
    long HerancaSimulada180s = 0, long HerancaAcertou = 0,
    long HerancaDivergiu = 0, long HerancaSemRetorno = 0,
    // Permanencia no terminal em sombra, aditivo.
    TerminalPermanenciaDto? TerminalPermanencia = null)
{
    public static MemoriaVeiculoDto De(MemoriaVeiculoEstado e) => new(
        e.Ativo, e.Habilitado, e.ConfiguracaoValida, e.ItsComplementarEnabled,
        e.Veiculos, e.MaxVeiculos, e.DescartesOverflow, e.CiclosObservados,
        e.Observacoes, e.ForaDeOrdemIgnoradas, e.SumiuDaFonte,
        e.VoltouSemSentido, e.VoltouOutroSentido, e.ConflitosEntreFontes,
        e.Recuperados, e.EpisodiosExpirados, e.Confirmados, e.Herdados,
        e.UltimoCicloEm,
        e.Funil is null ? null : new ContinuidadeFunilDto(e.Funil.EntradaBruta,
            e.Funil.AposDedupe, e.Funil.GpsVelho, e.Funil.TimestampIgnorado,
            e.Funil.SemEnriquecimento, e.Funil.EnriquecidoComSentido,
            e.Funil.EnriquecidoSemSentido),
        e.PresencaBrutaObservacoes, e.PresencaBrutaVeiculos,
        e.PresencaBrutaOverflow, e.PresencaBrutaExpirados, e.AusentesAte60s,
        e.Ausentes61a120s, e.Ausentes121a300s, e.AusentesAcima300s,
        e.TerminalCandidatos, e.TerminalRetornosOutroSentido,
        e.HerancaSimulada180s, e.HerancaAcertou, e.HerancaDivergiu,
        e.HerancaSemRetorno,
        TerminalPermanenciaDto.Criar(
            e.TerminalPermanenciaAte60s, e.TerminalPermanencia61a180s,
            e.TerminalPermanencia181a300s, e.TerminalPermanencia301a600s,
            e.TerminalPermanenciaAcima600s,
            e.TerminalPermanenciaSomaSegundos, e.TerminalSaiuMesmoSentido,
            e.TerminalExpirados, e.TerminalEmPermanencia));
}

// Permanencia no terminal: faixas e media so do retorno em outro
// sentido (desfecho que fecha a permanencia); saiu no mesmo sentido e
// expirado sao contados a parte. Media sem retorno vai nula.
public sealed record TerminalPermanenciaDto(
    long Ate60s, long De61a180s, long De181a300s, long De301a600s,
    long Acima600s, long SomaSegundos, long SaiuMesmoSentido,
    long Expirados, int EmPermanencia,
    long RetornosOutroSentido = 0, double? MediaSegundos = null)
{
    public static TerminalPermanenciaDto Criar(
        long ate60, long de61a180, long de181a300, long de301a600,
        long acima600, long somaSegundos, long saiuMesmoSentido,
        long expirados, int emPermanencia)
    {
        var retornos = ate60 + de61a180 + de181a300 + de301a600 + acima600;
        return new(ate60, de61a180, de181a300, de301a600, acima600,
            somaSegundos, saiuMesmoSentido, expirados, emPermanencia,
            retornos,
            retornos > 0 ? Math.Round((double)somaSegundos / retornos, 1)
                : null);
    }
}

public sealed record ContinuidadeFunilDto(long EntradaBruta, long AposDedupe,
    long GpsVelho, long TimestampIgnorado, long SemEnriquecimento,
    long EnriquecidoComSentido, long EnriquecidoSemSentido);

// ITS direcionada em sombra: episodio sumiu/sem sentido consultado por
// id_veiculo, com controle pareado. Achado so na ITS e nao confirmado;
// sucesso e so ponte correta julgada no retorno do GTFS. So metrica.
public sealed record ItsDirecionadaDto(
    bool Ativo, bool Habilitado, bool ConfiguracaoValida, bool PausadoFallback,
    long CiclosObservados, long CiclosPausadosFallback, int VeiculosAcompanhados,
    int EpisodiosAbertosSumiu, int EpisodiosAbertosSemSentido,
    int EpisodiosElegiveis, int PontesPendentes, long DescartesOverflow,
    long ConsultasHttp, long ConsultasEpisodio, long ConsultasControle,
    long ConsultasMinutoAnterior, long ConsultasFallbackMinuto2,
    int ConsultasUltimoMinuto, long RodadasSemOrcamento,
    long NaoAchadoEpisodio, long NaoAchadoControle,
    long ProviderIncompleto, long ProviderPending,
    long FalhasHttp, long FalhasTimeout, long Falhas429,
    long RegistrosBrutos, long RegistrosAposDedupe, long DuplicadosDescartados,
    long RegistrosOutroVeiculo, long RegistrosInvalidos,
    long PosicaoFornecedorZirix, long PosicaoFornecedorConecta,
    long PosicaoFornecedorOutro,
    long SentidoZirixPresente, long SentidoZirixAusente,
    long RouteConectaPresente, long TripConectaIgnorado,
    long ServicoSn884Mapeado, long ServicoDivergente,
    long GpsUtil, long GpsVelho, long GpsFuturo, long GpsIncoerente,
    long AchadoNaoConfirmado, long AchadoInutil,
    long PonteCorreta, long PonteErrada, long PonteErradaLinha,
    long PonteErradaSentido, long PonteErradaProgresso,
    long PonteErradaDistancia, long PonteSemRetorno,
    long ControleIdAchado, long ControleGpsUtil,
    long ControleDistanciaAte100m, long ControleDistancia101a300m,
    long ControleDistancia301a1000m, long ControleDistanciaAcima1000m,
    double ControleDistanciaSomaMetros,
    long ControleAtrasoAte30s, long ControleAtraso31a90s,
    long ControleAtrasoAcima90s, double ControleAtrasoSomaSegundos,
    long ControleSentidoConfere, long ControleSentidoDivergue,
    long ControleSentidoAusente,
    DateTimeOffset? UltimaConsultaEm, DateTimeOffset? UltimoCicloEm,
    IReadOnlyList<ItsDirecionadaEstratoDto> Estratos,
    IReadOnlyDictionary<string, long> ProvidersStatus,
    // Subgrupo seguro da ponte, aditivo; nulo so em payload antigo.
    ItsPonteSeguraDto? PonteSegura = null,
    // Estratos de julgamento da ponte, aditivo.
    IReadOnlyList<ItsPonteEstratoDto>? PonteEstratos = null,
    // Regra congelada da ponte, aditivo.
    ItsPonteCongeladaDto? PonteCongelada = null)
{
    public static ItsDirecionadaDto De(ItsDirecionadaShadowEstado e) => new(
        e.Ativo, e.Habilitado, e.ConfiguracaoValida, e.PausadoFallback,
        e.CiclosObservados, e.CiclosPausadosFallback, e.VeiculosAcompanhados,
        e.EpisodiosAbertosSumiu, e.EpisodiosAbertosSemSentido,
        e.EpisodiosElegiveis, e.PontesPendentes, e.DescartesOverflow,
        e.ConsultasHttp, e.ConsultasEpisodio, e.ConsultasControle,
        e.ConsultasMinutoAnterior, e.ConsultasFallbackMinuto2,
        e.ConsultasUltimoMinuto, e.RodadasSemOrcamento,
        e.NaoAchadoEpisodio, e.NaoAchadoControle,
        e.ProviderIncompleto, e.ProviderPending,
        e.FalhasHttp, e.FalhasTimeout, e.Falhas429,
        e.RegistrosBrutos, e.RegistrosAposDedupe, e.DuplicadosDescartados,
        e.RegistrosOutroVeiculo, e.RegistrosInvalidos,
        e.PosicaoFornecedorZirix, e.PosicaoFornecedorConecta,
        e.PosicaoFornecedorOutro,
        e.SentidoZirixPresente, e.SentidoZirixAusente,
        e.RouteConectaPresente, e.TripConectaIgnorado,
        e.ServicoSn884Mapeado, e.ServicoDivergente,
        e.GpsUtil, e.GpsVelho, e.GpsFuturo, e.GpsIncoerente,
        e.AchadoNaoConfirmado, e.AchadoInutil,
        e.PonteCorreta, e.PonteErrada, e.PonteErradaLinha,
        e.PonteErradaSentido, e.PonteErradaProgresso,
        e.PonteErradaDistancia, e.PonteSemRetorno,
        e.ControleIdAchado, e.ControleGpsUtil,
        e.ControleDistanciaAte100m, e.ControleDistancia101a300m,
        e.ControleDistancia301a1000m, e.ControleDistanciaAcima1000m,
        e.ControleDistanciaSomaMetros,
        e.ControleAtrasoAte30s, e.ControleAtraso31a90s,
        e.ControleAtrasoAcima90s, e.ControleAtrasoSomaSegundos,
        e.ControleSentidoConfere, e.ControleSentidoDivergue,
        e.ControleSentidoAusente, e.UltimaConsultaEm, e.UltimoCicloEm,
        e.Estratos.Select(x => new ItsDirecionadaEstratoDto(
            x.Tipo, x.Faixa, x.Elegiveis, x.Consultados)).ToArray(),
        e.ProvidersStatus,
        e.PonteSegura is null ? null : ItsPonteSeguraDto.De(e.PonteSegura),
        (e.PonteEstratos ?? []).Select(ItsPonteEstratoDto.De).ToArray(),
        e.PonteCongelada is null ? null
            : ItsPonteCongeladaDto.De(e.PonteCongelada));
}

// Subgrupo seguro da ponte ITS: mesma linha, mesmo sentido, progresso
// coerente/avancando e GPS novo, avaliado na consulta. Correta/errada/
// sem retorno sao o julgamento desse recorte no retorno do GTFS; as
// recusadas mostram onde o funil perde. So metrica, nada e exibido.
// Total/Acertou/Divergiu/OutroSentido/OutraLinha/ProgressoRegressivo e
// os percentuais sao os nomes do contrato do painel (adm PR #49),
// derivados dos mesmos contadores: total e quem entrou no subgrupo
// (seguras), desfechos e quem ja fechou (acertou+divergiu+sem retorno),
// pendentes e o resto (total - desfechos, nunca negativo), divergencia
// e sobre as julgadas (acertou+divergiu), sem retorno e sobre os
// desfechos fechados (pendente ainda nao e sem retorno) e cobertura e
// seguras sobre avaliadas. Entradas = desfechos + pendentes sempre.
// Percentual sem base vai nulo, nunca zero enganoso.
public sealed record ItsPonteSeguraDto(
    long Avaliadas, long Seguras,
    long RecusadaLinha, long RecusadaSentido,
    long RecusadaProgresso, long RecusadaGps,
    int Pendentes, long Correta, long Errada,
    long ErradaLinha, long ErradaSentido,
    long ErradaProgresso, long ErradaDistancia,
    long SemRetorno,
    long Total = 0, long Desfechos = 0, long Acertou = 0, long Divergiu = 0,
    long OutroSentido = 0, long OutraLinha = 0,
    long ProgressoRegressivo = 0,
    double? DivergenciaPercentual = null,
    double? SemRetornoPercentual = null,
    double? CoberturaPercentual = null)
{
    public static ItsPonteSeguraDto De(ItsPonteSeguraEstado e) => Criar(
        e.Avaliadas, e.Seguras, e.RecusadaLinha, e.RecusadaSentido,
        e.RecusadaProgresso, e.RecusadaGps, e.Pendentes, e.Correta,
        e.Errada, e.ErradaLinha, e.ErradaSentido, e.ErradaProgresso,
        e.ErradaDistancia, e.SemRetorno);

    public static ItsPonteSeguraDto Criar(
        long avaliadas, long seguras, long recusadaLinha,
        long recusadaSentido, long recusadaProgresso, long recusadaGps,
        int pendentes, long correta, long errada, long erradaLinha,
        long erradaSentido, long erradaProgresso, long erradaDistancia,
        long semRetorno)
    {
        var desfechos = correta + errada + semRetorno;
        // Pendente derivado dos contadores, nao do retrato: no processo
        // bate com as pontes aguardando retorno e no acumulado mantem
        // entradas = desfechos + pendentes mesmo apos restart (o
        // medidor instantaneo zerava e a conta nao fechava).
        var pendentesDerivados = (int)Math.Max(0, seguras - desfechos);
        return new(
            avaliadas, seguras, recusadaLinha, recusadaSentido,
            recusadaProgresso, recusadaGps, pendentesDerivados, correta,
            errada, erradaLinha, erradaSentido, erradaProgresso,
            erradaDistancia, semRetorno,
            Total: seguras, Desfechos: desfechos, Acertou: correta,
            Divergiu: errada,
            OutroSentido: erradaSentido, OutraLinha: erradaLinha,
            ProgressoRegressivo: erradaProgresso,
            DivergenciaPercentual: Percentual(errada, correta + errada),
            SemRetornoPercentual: Percentual(semRetorno, desfechos),
            CoberturaPercentual: Percentual(seguras, avaliadas));
    }

    private static double? Percentual(long parte, long todo) =>
        todo > 0 ? Math.Round(parte * 100.0 / todo, 2) : null;
}

// Regra congelada da ponte ITS: limiares fixos de
// ItsPonteRegraCongelada (ausencia 61-180s, progresso abaixo de 80%,
// mesma linha, sentido zirix igual e GPS ate 60s). O veredito so sai
// de coletando com 1000 julgadas: aprovada exige no maximo 11 erros
// por 1000 julgadas e sem retorno de no maximo 10% dos desfechos.
// Cobertura (entradas sobre avaliadas) vai sempre ao lado. So metrica,
// nada e exibido ao usuario.
public sealed record ItsPonteCongeladaDto(
    long Avaliadas, long Entradas,
    long RecusadaAusencia, long RecusadaLinha, long RecusadaSentido,
    long RecusadaProgresso, long RecusadaGps,
    long Pendentes, long Correta, long Errada,
    long ErradaLinha, long ErradaSentido,
    long ErradaProgresso, long ErradaDistancia,
    long SemRetorno,
    long Julgadas = 0, long Desfechos = 0,
    double? ErrosPor1000Julgadas = null,
    double? SemRetornoPercentual = null,
    double? CoberturaPercentual = null,
    long JulgadasMinimas = 1000, long ErrosMaximosPor1000 = 11,
    long SemRetornoMaximoPercentual = 10,
    bool AmostraMinimaAtingida = false,
    bool CriterioErrosAtendido = false,
    bool CriterioSemRetornoAtendido = false,
    bool ReprovadaAntecipada = false,
    string Veredito = "coletando")
{
    public static ItsPonteCongeladaDto De(ItsPonteCongeladaEstado e) =>
        Criar(e.Avaliadas, e.Entradas, e.RecusadaAusencia,
            e.RecusadaLinha, e.RecusadaSentido, e.RecusadaProgresso,
            e.RecusadaGps, e.Correta, e.Errada, e.ErradaLinha,
            e.ErradaSentido, e.ErradaProgresso, e.ErradaDistancia,
            e.SemRetorno);

    public static ItsPonteCongeladaDto Criar(
        long avaliadas, long entradas, long recusadaAusencia,
        long recusadaLinha, long recusadaSentido,
        long recusadaProgresso, long recusadaGps, long correta,
        long errada, long erradaLinha, long erradaSentido,
        long erradaProgresso, long erradaDistancia, long semRetorno)
    {
        var estado = new ItsPonteCongeladaEstado(
            avaliadas, entradas, recusadaAusencia, recusadaLinha,
            recusadaSentido, recusadaProgresso, recusadaGps,
            (int)Math.Max(0, entradas - (correta + errada + semRetorno)),
            correta, errada, erradaLinha, erradaSentido,
            erradaProgresso, erradaDistancia, semRetorno);
        return new(avaliadas, entradas, recusadaAusencia, recusadaLinha,
            recusadaSentido, recusadaProgresso, recusadaGps,
            estado.Pendentes, correta, errada, erradaLinha, erradaSentido,
            erradaProgresso, erradaDistancia, semRetorno,
            estado.Julgadas, estado.Desfechos,
            estado.ErrosPor1000Julgadas, estado.SemRetornoPercentual,
            estado.CoberturaPercentual,
            ItsPonteRegraCongelada.JulgadasMinimas,
            ItsPonteRegraCongelada.ErrosMaximosPor1000,
            ItsPonteRegraCongelada.SemRetornoMaximoPercentual,
            estado.AmostraMinimaAtingida, estado.CriterioErrosAtendido,
            estado.CriterioSemRetornoAtendido, estado.ReprovadaAntecipada,
            estado.Veredito);
    }
}

public sealed record ItsDirecionadaEstratoDto(
    string Tipo, string Faixa, long Elegiveis, long Consultados);

// Estrato de julgamento da ponte ITS: contagem bruta com denominador
// explicito. Divergencia e sobre julgadas (correta + errada); sem
// retorno e sobre desfechos fechados (correta + errada + sem retorno);
// pendentes e entradas menos desfechos. Percentual sem base vai nulo.
public sealed record ItsPonteEstratoDto(
    string Escopo, string Dimensao, string Valor,
    long Entradas, long Correta, long Errada,
    long ErradaLinha, long ErradaSentido, long ErradaProgresso,
    long ErradaDistancia, long SemRetorno,
    long Julgadas, long Desfechos, long Pendentes,
    double? DivergenciaPercentual, double? SemRetornoPercentual)
{
    public static ItsPonteEstratoDto De(ItsPonteEstratoEstado e) => new(
        e.Escopo, e.Dimensao, e.Valor, e.Entradas, e.Correta, e.Errada,
        e.ErradaLinha, e.ErradaSentido, e.ErradaProgresso,
        e.ErradaDistancia, e.SemRetorno, e.Julgadas, e.Desfechos,
        e.Pendentes, e.DivergenciaPercentual, e.SemRetornoPercentual);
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
    int VeiculosIdentidade, int MaxVeiculosIdentidade, long DescartesOverflow,
    long IdentidadeOverflow = 0, long ReguaOverflow = 0,
    long IdentidadeExpirados = 0, long ReguaExpirados = 0, int VeiculosRegua = 0)
{
    public static MemoriaDto De(EtaShadowEstadoProcesso e) => new(
        e.Pendentes, e.MaxPendentes, e.PendenteMaisAntigaEm, e.ProximaExpiracaoEm,
        e.CelulasEmMemoria, e.VeiculosIdentidade, e.MaxVeiculosIdentidade,
        e.DescartesOverflow, e.IdentidadeOverflow, e.ReguaOverflow,
        e.IdentidadeExpirados, e.ReguaExpirados, e.VeiculosRegua);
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

// Candidato de ETA em sombra sobre a tabela de trechos, pontuado nas mesmas
// previsoes do shadow atual. Cobertura e capturadas do candidato sobre as
// do atual nas mesmas celulas de linha/horizonte; a serie por dia compara
// atual, candidato e vies so nas previsoes que tiveram candidato.
public sealed record CandidatoDto(
    bool Habilitado, bool CapturaTrechosHabilitada, double VelocidadePadraoKmh,
    int MinContagemTrecho, EtaShadowTotais Totais,
    IReadOnlyList<ResumoChaveDto> PorHorizonte,
    IReadOnlyList<ResumoChaveDto> PorLinha,
    ViesDto Vies, IReadOnlyList<CandidatoDiaDto> PorDia)
{
    public static CandidatoDto De(EtaShadowOptions opcoes,
        IReadOnlyList<EtaShadowCelula> candidato, IReadOnlyList<EtaShadowCelula> vies,
        IReadOnlyList<EtaCandidatoDiaPonto> porDia) => new(
        opcoes.CandidatoTrechos, opcoes.CapturaTrechos,
        opcoes.TrechosVelocidadePadraoKmh, opcoes.TrechosMinContagem,
        EtaShadowTotais.De(candidato),
        AdminEtaShadowController.PorHorizontePublico(candidato),
        AdminEtaShadowController.PorLinhaPublico(candidato),
        new ViesDto(opcoes.ViesFatorHorizonteLongo, opcoes.ViesHorizonteMinimoMinutos,
            EtaShadowTotais.De(vies),
            AdminEtaShadowController.PorHorizontePublico(vies)),
        CandidatoDiaDto.De(porDia));
}

// Adversaria barata: correcao simples de vies do ETA longe.
public sealed record ViesDto(
    double FatorHorizonteLongo, int HorizonteMinimoMinutos,
    EtaShadowTotais Totais, IReadOnlyList<ResumoChaveDto> PorHorizonte);

public sealed record CandidatoDiaMetodoDto(
    long Capturadas, long Fechadas, long SemDesfecho,
    double? ErroMedioMinutos, double? ErroAbsolutoMedioMinutos,
    double? Acerto2MinPercentual, double? Acerto5MinPercentual,
    long ComTabela, long Fallback, double? ComTabelaPercentual);

public sealed record CandidatoDiaDto(
    string Dia, CandidatoDiaMetodoDto Atual, CandidatoDiaMetodoDto Candidato,
    CandidatoDiaMetodoDto Vies)
{
    public static IReadOnlyList<CandidatoDiaDto> De(
        IReadOnlyList<EtaCandidatoDiaPonto> pontos) => pontos
        .GroupBy(p => p.Dia).OrderBy(g => g.Key)
        .Select(g => new CandidatoDiaDto(
            g.Key.ToString("yyyy-MM-dd"),
            Metodo(g.Where(p => p.Metodo == "atual")),
            Metodo(g.Where(p => p.Metodo == "candidato_trechos")),
            Metodo(g.Where(p => p.Metodo == "vies_longe"))))
        .ToArray();

    private static CandidatoDiaMetodoDto Metodo(IEnumerable<EtaCandidatoDiaPonto> pontos)
    {
        var lista = pontos.ToArray();
        long Soma(Func<EtaCandidatoDiaPonto, long> campo) => lista.Sum(campo);
        var fechadas = Soma(p => p.Fechadas);
        var capturadas = Soma(p => p.Capturadas);
        var comTabela = Soma(p => p.ComTabela);
        static double? Minutos(double soma, long total) =>
            total > 0 ? Math.Round(soma / total / 60.0, 2) : null;
        static double? Percentual(long parte, long total) =>
            total > 0 ? Math.Round(100.0 * parte / total, 2) : null;
        return new CandidatoDiaMetodoDto(
            capturadas, fechadas, Soma(p => p.SemDesfecho),
            Minutos(lista.Sum(p => p.SomaErroSegundos), fechadas),
            Minutos(lista.Sum(p => p.SomaErroAbsolutoSegundos), fechadas),
            Percentual(Soma(p => p.Acerto2Min), fechadas),
            Percentual(Soma(p => p.Acerto5Min), fechadas),
            comTabela, Soma(p => p.Fallback),
            Percentual(comTabela, capturadas));
    }
}

// Tabela de trechos: cobertura, registros e tamanho contra o mesmo teto de
// disco do shadow. ParadoPorTeto vale para a coleta inteira.
public sealed record TrechosDto(
    bool CapturaHabilitada, bool CandidatoHabilitado, bool ParadoPorTeto,
    long Registros, long TrechosDistintos, long Observacoes, long LinhasComTrecho,
    long TamanhoBytes, double TamanhoMb, int TetoMb, double PercentualTeto,
    DateTimeOffset? UltimaAtualizacaoEm, int TrechosEmMemoria,
    int MaxTrechosMemoria, int EstruturasEmMemoria,
    long ObservadosDesdeInicio, long DescartadosDesdeInicio,
    long DescartesOverflow, long EstimativasCandidatoDesdeInicio,
    long EstimativasSemEstruturaDesdeInicio, DateTimeOffset? UltimaCargaEm)
{
    public static TrechosDto De(EtaShadowOptions opcoes, bool paradoPorTeto,
        TrechosArmazenamento armazenamento, TrechosEtaEstado? estado) => new(
        opcoes.CapturaTrechos, opcoes.CandidatoTrechos, paradoPorTeto,
        armazenamento.Registros, armazenamento.TrechosDistintos,
        armazenamento.Observacoes, armazenamento.LinhasComTrecho,
        armazenamento.TamanhoBytes,
        Math.Round(armazenamento.TamanhoBytes / 1024.0 / 1024.0, 3),
        opcoes.OrcamentoMb,
        opcoes.OrcamentoMb > 0
            ? Math.Round(100.0 * armazenamento.TamanhoBytes
                / (opcoes.OrcamentoMb * 1024.0 * 1024.0), 4) : 0,
        armazenamento.UltimaAtualizacaoEm,
        estado?.TrechosEmMemoria ?? 0, opcoes.MaxTrechosMemoria,
        estado?.EstruturasEmMemoria ?? 0,
        estado?.TrechosObservadosProcesso ?? 0,
        estado?.TrechosDescartadosProcesso ?? 0,
        estado?.DescartesOverflow ?? 0,
        estado?.EstimativasCandidatoProcesso ?? 0,
        estado?.EstimativasSemEstruturaProcesso ?? 0,
        estado?.UltimaCargaEm);
}

// Leitura dos trechos de um sentido para o mapa do painel: todas as
// celulas tipo de dia x faixa numa resposta so. Tracado e paradas nao vem
// daqui; a tela reaproveita /admin/estrutura e casa pela ocorrencia.
public sealed record EtaShadowTrechosMapaDto(
    DateTimeOffset GeradoEm, bool Ativo, bool Habilitado, string? MotivoInativo,
    string Linha, Guid SentidoId, Guid PadraoVersaoId,
    int TotalCelulas, bool Truncado, IReadOnlyList<TrechoMapaDto> Trechos);

// Uma celula agregada: tempo medio observado entre as duas paradas
// consecutivas naquela faixa. Desvio padrao populacional derivado da soma
// de quadrados gravada. Distancia e velocidade vem da estrutura da versao
// quando as ocorrencias ainda existem; sem estrutura, vem nulas e a tela
// usa a distancia acumulada dela. Ausencia de celula e "sem dado".
public sealed record TrechoMapaDto(
    Guid OcorrenciaOrigemId, Guid OcorrenciaDestinoId,
    Guid? ParadaOrigemId, Guid? ParadaDestinoId,
    int? OrdemOrigem, int? OrdemDestino,
    string TipoDia, string Faixa, long Contagem,
    double TempoMedioSegundos, double? DesvioPadraoSegundos,
    double? DistanciaMetros, double? VelocidadeMediaKmh)
{
    // Semaforos da malha OSM no trecho, pista para explicar trecho
    // lento. Nulo quando o lote de semaforos nao cobre a versao.
    public int? Semaforos { get; init; }

    public static TrechoMapaDto De(TrechoAgregadoLeitura celula)
    {
        var media = celula.SomaSegundos / celula.Contagem;
        // Variancia populacional: E[x2] - media2. O max com zero protege
        // de negativo minusculo por arredondamento de ponto flutuante.
        var variancia = Math.Max(0,
            celula.SomaQuadradosSegundos / celula.Contagem - media * media);
        var distancia = CalcularDistanciaMetros(celula);
        return new TrechoMapaDto(
            celula.OcorrenciaOrigemId, celula.OcorrenciaDestinoId,
            celula.ParadaOrigemId, celula.ParadaDestinoId,
            celula.OrdemOrigem, celula.OrdemDestino,
            celula.TipoDia, celula.Faixa, celula.Contagem,
            Math.Round(media, 2), Math.Round(Math.Sqrt(variancia), 2),
            distancia.HasValue ? Math.Round(distancia.Value, 1) : null,
            distancia is > 0 && media > 0
                ? Math.Round(distancia.Value / media * 3.6, 2) : null)
        {
            Semaforos = celula.Semaforos
        };
    }

    // Mesma regra do candidato: diferenca da distancia acumulada, com a
    // posicao no tracado x comprimento como reserva quando a acumulada
    // nao anda (estrutura antiga ou trecho de volta de linha circular).
    private static double? CalcularDistanciaMetros(TrechoAgregadoLeitura celula)
    {
        if (celula.DistanciaAcumuladaOrigemMetros is { } origem
            && celula.DistanciaAcumuladaDestinoMetros is { } destino
            && destino - origem > 0)
            return destino - origem;
        if (celula.PosicaoTracadoOrigem is { } posicaoOrigem
            && celula.PosicaoTracadoDestino is { } posicaoDestino
            && celula.ComprimentoPadraoMetros is > 0
            && (posicaoDestino - posicaoOrigem) * celula.ComprimentoPadraoMetros > 0)
            return (posicaoDestino - posicaoOrigem) * celula.ComprimentoPadraoMetros.Value;
        return null;
    }
}

// Comparacao pareada: mesma previsao, mesma chegada real, tres metodos.
// So entra previsao que teve candidato e hibrido; vitoria e menor erro
// absoluto na mesma previsao, empate nao conta para ninguem.
public sealed record EtaPareadoMetodoDto(
    double? ErroAbsolutoMedioSegundos, double? ErroMedioSegundos,
    double? Acerto2MinPercentual, double? Acerto5MinPercentual,
    long Vitorias, double? VitoriasPercentual);

public sealed record EtaPareadoMetodosDto(
    EtaPareadoMetodoDto Atual, EtaPareadoMetodoDto Candidato,
    EtaPareadoMetodoDto Hibrido);

public sealed record EtaPareadoHorizonteDto(
    string Horizonte, long Comparacoes,
    EtaPareadoMetodoDto Atual, EtaPareadoMetodoDto Candidato,
    EtaPareadoMetodoDto Hibrido);

public sealed record EtaPareadoLinhaDto(
    string CodigoLinha, long Comparacoes,
    EtaPareadoMetodoDto Atual, EtaPareadoMetodoDto Candidato,
    EtaPareadoMetodoDto Hibrido);

public sealed record EtaPareadoFaixaDto(
    string Faixa, long Comparacoes,
    EtaPareadoMetodoDto Atual, EtaPareadoMetodoDto Candidato,
    EtaPareadoMetodoDto Hibrido);

public sealed record EtaPareadoDto(
    bool Habilitado, int Dias, string Desde, string? Linha,
    long Capturadas, long Comparacoes, long SemDesfecho,
    double? CoberturaPercentual, EtaPareadoMetodosDto Metodos,
    IReadOnlyList<EtaPareadoHorizonteDto> PorHorizonte,
    IReadOnlyList<EtaPareadoLinhaDto> PorLinha,
    IReadOnlyList<EtaPareadoFaixaDto> PorFaixa)
{
    private static readonly string[] OrdemHorizonte =
        ["0-2", "2-5", "5-10", "10-20", "20+"];

    public static EtaPareadoDto De(bool habilitado, int dias, DateOnly desde,
        string? linha, IReadOnlyList<EtaPareadoPonto> pontos)
    {
        var capturadas = pontos.Sum(p => p.Capturadas);
        var comparacoes = pontos.Sum(p => p.Comparacoes);
        var semDesfecho = pontos.Sum(p => p.SemDesfecho);
        return new EtaPareadoDto(
            habilitado, dias, desde.ToString("yyyy-MM-dd"), linha,
            capturadas, comparacoes, semDesfecho,
            comparacoes + semDesfecho > 0
                ? Math.Round(100.0 * comparacoes / (comparacoes + semDesfecho), 2)
                : null,
            MontarMetodos(pontos),
            pontos.GroupBy(p => p.Horizonte)
                .OrderBy(g => Array.IndexOf(OrdemHorizonte, g.Key))
                .Select(g => { var m = MontarMetodos(g.ToArray());
                    return new EtaPareadoHorizonteDto(g.Key,
                        g.Sum(p => p.Comparacoes), m.Atual, m.Candidato, m.Hibrido); })
                .ToArray(),
            pontos.GroupBy(p => p.CodigoLinha).OrderBy(g => g.Key)
                .Select(g => { var m = MontarMetodos(g.ToArray());
                    return new EtaPareadoLinhaDto(g.Key,
                        g.Sum(p => p.Comparacoes), m.Atual, m.Candidato, m.Hibrido); })
                .ToArray(),
            pontos.GroupBy(p => p.Faixa).OrderBy(g => g.Key)
                .Select(g => { var m = MontarMetodos(g.ToArray());
                    return new EtaPareadoFaixaDto(g.Key,
                        g.Sum(p => p.Comparacoes), m.Atual, m.Candidato, m.Hibrido); })
                .ToArray());
    }

    private static EtaPareadoMetodosDto MontarMetodos(
        IReadOnlyList<EtaPareadoPonto> pontos)
    {
        var comparacoes = pontos.Sum(p => p.Comparacoes);
        EtaPareadoMetodoDto Metodo(Func<EtaPareadoPonto, double> somaErro,
            Func<EtaPareadoPonto, double> somaAbs,
            Func<EtaPareadoPonto, long> acerto2,
            Func<EtaPareadoPonto, long> acerto5,
            Func<EtaPareadoPonto, long> vitorias)
        {
            static double? Media(double soma, long total) =>
                total > 0 ? Math.Round(soma / total, 1) : null;
            static double? Percentual(long parte, long total) =>
                total > 0 ? Math.Round(100.0 * parte / total, 2) : null;
            return new EtaPareadoMetodoDto(
                Media(pontos.Sum(somaAbs), comparacoes),
                Media(pontos.Sum(somaErro), comparacoes),
                Percentual(pontos.Sum(acerto2), comparacoes),
                Percentual(pontos.Sum(acerto5), comparacoes),
                pontos.Sum(vitorias),
                Percentual(pontos.Sum(vitorias), comparacoes));
        }
        return new EtaPareadoMetodosDto(
            Metodo(p => p.SomaErroAtual, p => p.SomaAbsAtual,
                p => p.Acerto2Atual, p => p.Acerto5Atual, p => p.VitoriasAtual),
            Metodo(p => p.SomaErroCandidato, p => p.SomaAbsCandidato,
                p => p.Acerto2Candidato, p => p.Acerto5Candidato,
                p => p.VitoriasCandidato),
            Metodo(p => p.SomaErroHibrido, p => p.SomaAbsHibrido,
                p => p.Acerto2Hibrido, p => p.Acerto5Hibrido,
                p => p.VitoriasHibrido));
    }
}
