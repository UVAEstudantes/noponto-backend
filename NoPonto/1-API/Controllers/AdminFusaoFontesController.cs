using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.GPS;
using NoPonto.Data.Repositories;

namespace NoPonto.API.Controllers;

// Leitura da fusao de fontes em sombra (continuidade fatia 1): atual GTFS
// x fusao GTFS/Zirix/Conecta pareados, campos recuperados com origem e
// idade, retorno julgado, feed vazio/anomalo, linhas piloto e custo.
// Protegido pela chave de admin como as demais rotas em /admin. Processo
// e a foto desde a subida da API; acumulado soma os agregados persistidos
// da fonte fusao_fontes na janela pedida (sobrevive a restart).
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/eta-shadow/fusao-fontes")]
[Produces("application/json")]
public sealed class AdminFusaoFontesController(
    FusaoFontesShadowService? fusao = null,
    ColetaAgregadosService? coletaAgregados = null,
    ColetaAgregadosRepository? coletaAgregadosRepository = null)
    : ControllerBase
{
    /// <summary>Fusao de fontes em sombra: cobertura, recuperacao, retorno e custo.</summary>
    /// <param name="dias">Janela do acumulado em dias (1 a 90, padrao 7).</param>
    /// <param name="ct">Cancelamento da requisicao.</param>
    [HttpGet]
    [ProducesResponseType<FusaoFontesDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<FusaoFontesDto>> FusaoFontes(
        CancellationToken ct, [FromQuery] int dias = 7)
    {
        var janela = Math.Clamp(dias <= 0 ? 7 : dias, 1, 90);
        var estado = fusao?.Estado();
        var processo = estado is null ? null
            : FusaoFontesJanelaDto.De(estado.Contadores, estado.Medidores,
                estado);
        FusaoFontesJanelaDto? acumulado = null;
        FusaoFontesColetaDto? coleta = null;
        if (coletaAgregados is not null)
        {
            var coletaEstado = coletaAgregados.Estado();
            try
            {
                var fontes = coletaAgregadosRepository is null
                    ? []
                    : await coletaAgregadosRepository.ResumoAsync(
                        DateTimeOffset.UtcNow.AddDays(-janela), ct);
                var armazenamento = coletaAgregadosRepository is null
                    ? null
                    : await coletaAgregadosRepository.ArmazenamentoAsync(ct);
                var fonte = fontes.FirstOrDefault(
                    f => f.Fonte == ColetaFontes.FusaoFontes);
                if (fonte is not null)
                    acumulado = FusaoFontesJanelaDto.De(fonte.Contadores,
                        fonte.MedidoresMaximos, null,
                        fonte.PrimeiraHoraUtc, fonte.UltimaHoraUtc,
                        fonte.HorasComColeta);
                coleta = new FusaoFontesColetaDto(
                    coletaEstado.Habilitado, coletaEstado.ConfiguracaoValida,
                    coletaEstado.FlushSegundos, coletaEstado.RetencaoDias,
                    coletaEstado.UltimoFlushEm, coletaEstado.TotalFlushes,
                    coletaEstado.UltimoErroEm, coletaEstado.UltimoErroTipo,
                    armazenamento?.Linhas ?? 0,
                    armazenamento?.TamanhoBytes ?? 0);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                coleta = new FusaoFontesColetaDto(
                    coletaEstado.Habilitado, coletaEstado.ConfiguracaoValida,
                    coletaEstado.FlushSegundos, coletaEstado.RetencaoDias,
                    coletaEstado.UltimoFlushEm, coletaEstado.TotalFlushes,
                    coletaEstado.UltimoErroEm, coletaEstado.UltimoErroTipo,
                    0, 0, ex.GetType().Name);
            }
        }
        return Ok(new FusaoFontesDto(
            DateTimeOffset.UtcNow,
            estado?.Ativo ?? false,
            estado?.Habilitado ?? false,
            estado?.ConfiguracaoValida ?? false,
            fusao?.Options.CadenciaSegundos ?? 0,
            estado?.IniciadoEm,
            estado?.UltimoCicloEm,
            janela,
            processo,
            acumulado,
            coleta,
            FusaoFontesCriterioDto.Avaliar(acumulado ?? processo)));
    }
}

public sealed record FusaoFontesDto(
    DateTimeOffset AtualizadoEm,
    bool Ativo,
    bool Habilitado,
    bool ConfiguracaoValida,
    int CadenciaSegundos,
    DateTimeOffset? ProcessoInicioEm,
    DateTimeOffset? UltimoCicloEm,
    int JanelaDias,
    FusaoFontesJanelaDto? Processo,
    FusaoFontesJanelaDto? Acumulado,
    FusaoFontesColetaDto? Coleta,
    IReadOnlyList<FusaoFontesCriterioDto> CriteriosDecisao);

public sealed record FusaoFontesColetaDto(
    bool Habilitado, bool ConfiguracaoValida, int FlushSegundos,
    int RetencaoDias, DateTimeOffset? UltimoFlushEm, long TotalFlushes,
    DateTimeOffset? UltimoErroEm, string? UltimoErroTipo,
    long LinhasTabela, long TamanhoBytesTabela,
    string? ErroLeitura = null);

public sealed record FusaoFontesCoberturaDto(
    long Veiculos, long Servico, long Sentido, long Route, long Trip,
    long Shape, long VelocidadeValida, long Direcao,
    double? ServicoPercentual, double? SentidoPercentual,
    double? RoutePercentual, double? TripPercentual,
    double? ShapePercentual, double? VelocidadeValidaPercentual,
    double? DirecaoPercentual);

public sealed record FusaoFontesCampoDto(
    string Campo, long FusaoTotal, long Recuperados,
    long OrigemGtfs, long OrigemZirix, long OrigemConecta,
    double? IdadeMediaSegundos);

public sealed record FusaoFontesSentinelaDto(
    string Origem, long VelocidadeInvalida, long DirecaoAusente);

public sealed record FusaoFontesFeedDto(
    long Ciclos, long Vazio, long Falha, long Parcial,
    long AnomaloQueda, long AnomaloIdade,
    string? UltimoStatus, int? VeiculosUltimoCiclo,
    long VeiculosMaximoHora,
    DateTimeOffset? UltimoVazioEm, DateTimeOffset? UltimoAnomaloEm);

public sealed record FusaoFontesRetornoDto(
    long Julgados, long FusaoCorreta, long FusaoErradaLinha,
    long FusaoErradaSentido, double? ErroPercentual,
    long SemRetorno, long SemFusao, long SentidoIncomparavel,
    double? CiclosAusenteMedia);

public sealed record FusaoFontesLinhaPilotoDto(
    string Linha, long AtualVeiculos, long FusaoVeiculos,
    long AtualSentido, long FusaoSentido,
    long RecuperadoPosicao, long RecuperadoSentido,
    long RetornoJulgados, long RetornoFusaoCorreta,
    long RetornoFusaoErrada, long RetornoSemRetorno);

public sealed record FusaoFontesCustoDto(
    long RegistrosProcessados, long RegistrosGtfs, long RegistrosZirix,
    long RegistrosConecta, long LeiturasGtfs, long LeiturasIts,
    long GtfsReutilizado, long ItsReutilizado, long EstadoVeiculosMaximo,
    long EpisodiosAbertosMaximo, long DescartesOverflow,
    long CandidatosExcluidosIdade,
    double? TempoCicloMedioMs, long TempoCicloMaximoMs,
    double? TempoLeituraGtfsMedioMs, double? TempoLeituraItsMedioMs);

public sealed record FusaoFontesJanelaDto(
    DateTimeOffset? DesdeEm, DateTimeOffset? AteEm, int? HorasComColeta,
    long Ciclos, long CiclosPausadosGtfsIndisponivel, long CiclosSemFusao,
    FusaoFontesCoberturaDto Atual, FusaoFontesCoberturaDto Fusao,
    long EmAmbos, long SoAtual, long SoFusao,
    IReadOnlyList<FusaoFontesCampoDto> Campos,
    IReadOnlyList<FusaoFontesSentinelaDto> Sentinelas,
    long DivergenciaServico, long DivergenciaSentido,
    long SentidoIncomparavel,
    FusaoFontesRetornoDto Retorno,
    FusaoFontesRetornoDto Estreia,
    FusaoFontesFeedDto FeedGtfs, FusaoFontesFeedDto FeedIts,
    IReadOnlyList<FusaoFontesLinhaPilotoDto> LinhasPiloto,
    FusaoFontesCustoDto Custo,
    long CiclosGtfsVazioComFusao = 0, long CiclosItsSemGtfs = 0,
    FusaoFontesCoberturaDto? ItsSemGtfs = null)
{
    private static readonly string[] CamposNomes =
        ["posicao", "servico", "sentido", "route", "trip", "shape",
            "velocidade", "direcao"];

    public static FusaoFontesJanelaDto De(
        IReadOnlyDictionary<string, long> c,
        IReadOnlyDictionary<string, long> m,
        FusaoFontesEstado? estado,
        DateTimeOffset? desdeEm = null, DateTimeOffset? ateEm = null,
        int? horasComColeta = null)
    {
        long V(string chave) => c.GetValueOrDefault(chave);
        long M(string chave) => m.GetValueOrDefault(chave);
        double? Pct(long parte, long total) =>
            total <= 0 ? null : Math.Round(100.0 * parte / total, 2);
        double? Media(long soma, long amostras) =>
            amostras <= 0 ? null : Math.Round((double)soma / amostras, 2);

        FusaoFontesCoberturaDto Cobertura(string prefixo)
        {
            var veiculos = V($"{prefixo}_veiculos");
            return new FusaoFontesCoberturaDto(
                veiculos,
                V($"{prefixo}_servico"), V($"{prefixo}_sentido"),
                V($"{prefixo}_route"), V($"{prefixo}_trip"),
                V($"{prefixo}_shape"), V($"{prefixo}_velocidade_valida"),
                V($"{prefixo}_direcao"),
                Pct(V($"{prefixo}_servico"), veiculos),
                Pct(V($"{prefixo}_sentido"), veiculos),
                Pct(V($"{prefixo}_route"), veiculos),
                Pct(V($"{prefixo}_trip"), veiculos),
                Pct(V($"{prefixo}_shape"), veiculos),
                Pct(V($"{prefixo}_velocidade_valida"), veiculos),
                Pct(V($"{prefixo}_direcao"), veiculos));
        }

        FusaoFontesRetornoDto Retorno(string prefixo, bool comSemRetorno)
        {
            var julgados = V($"{prefixo}_julgados");
            var errada = V($"{prefixo}_fusao_errada_linha")
                + V($"{prefixo}_fusao_errada_sentido");
            return new FusaoFontesRetornoDto(
                julgados, V($"{prefixo}_fusao_correta"),
                V($"{prefixo}_fusao_errada_linha"),
                V($"{prefixo}_fusao_errada_sentido"),
                Pct(errada, julgados),
                comSemRetorno ? V("retorno_sem_retorno") : 0,
                comSemRetorno ? V("retorno_sem_fusao") : 0,
                comSemRetorno ? V("retorno_sentido_incomparavel") : 0,
                comSemRetorno
                    ? Media(V("retorno_ciclos_ausente_soma"), julgados)
                    : null);
        }

        FusaoFontesFeedDto Feed(string feed, string? ultimoStatus,
            int? veiculosUltimo, DateTimeOffset? ultimoVazio,
            DateTimeOffset? ultimoAnomalo) => new(
            V($"feed_{feed}_ciclos"), V($"feed_{feed}_vazio"),
            V($"feed_{feed}_falha"), V($"feed_{feed}_parcial"),
            V($"feed_{feed}_anomalo_queda"), V($"feed_{feed}_anomalo_idade"),
            ultimoStatus, veiculosUltimo,
            M($"feed_{feed}_veiculos_maximo_hora"),
            ultimoVazio, ultimoAnomalo);

        var fusaoCobertura = Cobertura("fusao");
        return new FusaoFontesJanelaDto(
            desdeEm ?? estado?.IniciadoEm,
            ateEm ?? estado?.UltimoCicloEm,
            horasComColeta,
            V("ciclos"), V("ciclos_pausados_gtfs_indisponivel"),
            V("ciclos_sem_fusao"),
            Cobertura("atual"), fusaoCobertura,
            V("em_ambos"), V("so_atual"), V("so_fusao"),
            CamposNomes.Select(campo => new FusaoFontesCampoDto(
                campo,
                campo == "posicao" ? fusaoCobertura.Veiculos
                    : campo == "velocidade" ? V("fusao_velocidade_valida")
                    : V($"fusao_{campo}"),
                V($"recuperado_{campo}"),
                V($"origem_{campo}_gtfs"), V($"origem_{campo}_zirix"),
                V($"origem_{campo}_conecta"),
                Media(V($"idade_{campo}_soma_segundos"),
                    V($"idade_{campo}_amostras")))).ToArray(),
            new[] { "gtfs", "zirix", "conecta" }
                .Select(origem => new FusaoFontesSentinelaDto(origem,
                    V($"sentinela_velocidade_{origem}"),
                    V($"sentinela_direcao_{origem}"))).ToArray(),
            V("divergencia_servico"), V("divergencia_sentido"),
            V("sentido_incomparavel"),
            Retorno("retorno", true),
            Retorno("estreia", false),
            Feed("gtfs", estado?.UltimoStatusGtfs,
                estado?.VeiculosUltimoCicloGtfs,
                estado?.UltimoVazioGtfsEm, estado?.UltimoAnomaloGtfsEm),
            Feed("its", estado?.UltimoStatusIts,
                estado?.VeiculosUltimoCicloIts,
                estado?.UltimoVazioItsEm, estado?.UltimoAnomaloItsEm),
            new[] { "838", "855", "884" }.Select(linha =>
                new FusaoFontesLinhaPilotoDto(linha,
                    V($"linha_{linha}_atual_veiculos"),
                    V($"linha_{linha}_fusao_veiculos"),
                    V($"linha_{linha}_atual_sentido"),
                    V($"linha_{linha}_fusao_sentido"),
                    V($"linha_{linha}_recuperado_posicao"),
                    V($"linha_{linha}_recuperado_sentido"),
                    V($"linha_{linha}_retorno_julgados"),
                    V($"linha_{linha}_retorno_fusao_correta"),
                    V($"linha_{linha}_retorno_fusao_errada"),
                    V($"linha_{linha}_retorno_sem_retorno"))).ToArray(),
            new FusaoFontesCustoDto(
                V("registros_processados"), V("registros_gtfs"),
                V("registros_zirix"), V("registros_conecta"),
                V("leituras_gtfs"), V("leituras_its"), V("gtfs_reutilizado"),
                V("its_reutilizado"),
                M("estado_veiculos"), M("episodios_abertos"),
                V("descartes_overflow"), V("candidatos_excluidos_idade"),
                Media(V("tempo_ciclo_ms_soma"), V("ciclos")),
                M("tempo_ciclo_ms_maximo"),
                Media(V("tempo_leitura_gtfs_ms_soma"), V("leituras_gtfs")),
                Media(V("tempo_leitura_its_ms_soma"), V("leituras_its"))),
            V("ciclos_gtfs_vazio_com_fusao"), V("ciclos_its_sem_gtfs"),
            Cobertura("its_sem_gtfs"));
    }
}

public sealed record FusaoFontesCriterioDto(
    string Codigo, string Descricao, string Limiar,
    string? ValorAtual, bool? Atendido)
{
    // Criterios escritos antes da coleta: promover a fusao exige amostra
    // julgada suficiente, erro baixo no retorno, ganho real de cobertura,
    // feeds sem anomalia frequente e custo dentro do teto. Atendido nulo
    // e amostra insuficiente, nao reprovacao. A decisao final e humana.
    public static IReadOnlyList<FusaoFontesCriterioDto> Avaliar(
        FusaoFontesJanelaDto? janela)
    {
        if (janela is null)
            return
            [
                new("sem_coleta",
                    "Sem coleta ainda: a coleta e ligada por padrao; aguardar os primeiros ciclos ou conferir se FusaoFontesShadow__Enabled=false nao esta no ambiente.",
                    "-", null, null),
            ];
        var julgados = janela.Retorno.Julgados + janela.Estreia.Julgados;
        var errada = janela.Retorno.FusaoErradaLinha
            + janela.Retorno.FusaoErradaSentido
            + janela.Estreia.FusaoErradaLinha
            + janela.Estreia.FusaoErradaSentido;
        var erroPct = julgados <= 0 ? (double?)null
            : Math.Round(100.0 * errada / julgados, 2);
        var ganhoPosicaoPct = janela.Atual.Veiculos <= 0 ? (double?)null
            : Math.Round(100.0 * janela.SoFusao / janela.Atual.Veiculos, 2);
        var sentidoRecuperado = janela.Campos
            .FirstOrDefault(x => x.Campo == "sentido")?.Recuperados ?? 0;
        var ganhoSentidoPct = janela.Atual.Veiculos <= 0 ? (double?)null
            : Math.Round(100.0 * sentidoRecuperado / janela.Atual.Veiculos, 2);
        var anomalos = janela.FeedGtfs.AnomaloQueda
            + janela.FeedGtfs.AnomaloIdade
            + janela.FeedIts.AnomaloQueda + janela.FeedIts.AnomaloIdade;
        var ciclosFeed = janela.FeedGtfs.Ciclos + janela.FeedIts.Ciclos;
        var anomaliaPct = ciclosFeed <= 0 ? (double?)null
            : Math.Round(100.0 * anomalos / ciclosFeed, 2);
        return
        [
            new("amostra_julgada",
                "Retornos e estreias julgados no retorno ao atual.",
                ">= 200", julgados.ToString(), julgados >= 200),
            new("erro_fusao_retorno",
                "Fusao afirmou linha/sentido errado durante a ausencia.",
                "<= 2%", erroPct?.ToString("0.00") is { } e ? $"{e}%" : null,
                erroPct is null ? null : erroPct <= 2),
            new("ganho_cobertura_posicao",
                "Veiculos-ciclo so na fusao sobre veiculos-ciclo do atual.",
                ">= 1%",
                ganhoPosicaoPct?.ToString("0.00") is { } g ? $"{g}%" : null,
                ganhoPosicaoPct is null ? null : ganhoPosicaoPct >= 1),
            new("ganho_sentido",
                "Sentido recuperado pela fusao sobre veiculos-ciclo do atual.",
                ">= 5%",
                ganhoSentidoPct?.ToString("0.00") is { } s ? $"{s}%" : null,
                ganhoSentidoPct is null ? null : ganhoSentidoPct >= 5),
            new("feed_anomalo",
                "Ciclos de feed vazios/anomalos nao podem dominar a leitura.",
                "<= 5% dos ciclos de feed",
                anomaliaPct?.ToString("0.00") is { } a ? $"{a}%" : null,
                anomaliaPct is null ? null : anomaliaPct <= 5),
            new("custo_estado",
                "Estado dentro do teto, sem descarte por overflow.",
                "descartes = 0",
                janela.Custo.DescartesOverflow.ToString(),
                janela.Custo.DescartesOverflow == 0),
            new("periodo_coleta",
                "Coleta acumulada cobrindo dias uteis antes de promover.",
                ">= 72 horas com coleta",
                janela.HorasComColeta?.ToString(),
                janela.HorasComColeta is null
                    ? null
                    : janela.HorasComColeta >= 72),
        ];
    }
}
