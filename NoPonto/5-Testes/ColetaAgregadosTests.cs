using NoPonto.API.Controllers;
using NoPonto.Application.GPS;
using NoPonto.Data.Repositories;
using Xunit;

namespace NoPonto.Tests;

public sealed class ColetaAgregadosTests
{
    private static readonly DateTimeOffset Agora =
        DateTimeOffset.Parse("2026-12-24T13:37:42Z");

    private static MemoriaVeiculoEstado Continuidade(
        bool ativo = true, long ciclos = 100, long sumiu = 10,
        long recuperados = 7, int veiculos = 900, int ausentes300 = 12) =>
        new(ativo, ativo, true, false, veiculos, 5000, 3, ciclos, 5000, 2,
            sumiu, 4, 1, 0, recuperados, 5, 800, 60, Agora,
            new ContinuidadeFunil(6000, 5800, 100, 20, 80, 5200, 600),
            PresencaBrutaObservacoes: 6100, PresencaBrutaVeiculos: 950,
            PresencaBrutaOverflow: 0, PresencaBrutaExpirados: 30,
            AusentesAte60s: 40, Ausentes61a120s: 25, Ausentes121a300s: 15,
            AusentesAcima300s: ausentes300,
            TerminalCandidatos: 9, TerminalRetornosOutroSentido: 6,
            HerancaSimulada180s: 50, HerancaAcertou: 31,
            HerancaDivergiu: 8, HerancaSemRetorno: 11);

    private static ItsDirecionadaShadowEstado Its(
        bool ativo = true, long consultas = 20, long ponteCorreta = 3,
        long ponteErrada = 1, int pontesPendentes = 2,
        bool pausadoFallback = false) =>
        new(ativo, ativo, true, pausadoFallback,
            200, 5, 850, 30, 10, 12, pontesPendentes, 0,
            consultas, 17, 3, 18, 2, 4, 6,
            9, 1, 2, 1, 1, 0, 0,
            40, 35, 5, 0, 0, 20, 15, 0,
            25, 10, 12, 4, 6, 2,
            14, 3, 1, 2, 4, 3,
            ponteCorreta, ponteErrada, 0, 1, 0, 0, 2,
            3, 3, 1, 1, 1, 0, 450.6,
            2, 1, 0, 95.4, 2, 1, 0,
            Agora, Agora,
            [
                new ItsDirecionadaEstratoEstado("sumiu", "61-120", 30, 10),
                new ItsDirecionadaEstratoEstado("sem_sentido", ">300", 8, 2),
            ],
            new Dictionary<string, long>
            {
                ["zirix=ok"] = 18, ["conecta=pending"] = 2,
            },
            PonteSegura: new ItsPonteSeguraEstado(
                10, 6, 0, 2, 1, 1, 2, 4, 1, 0, 1, 0, 0, 1),
            PonteEstratos:
            [
                new ItsPonteEstratoEstado("geral", "duracao", "acima_300",
                    10, 4, 2, 0, 2, 0, 0, 3),
                new ItsPonteEstratoEstado("segura", "idade_sentido",
                    "acima_90", 6, 1, 2, 0, 2, 0, 0, 2),
            ]);

    [Fact]
    public void PrimeiroFlushGravaAcumuladoNoBaldeDaHora()
    {
        var servico = new ColetaAgregadosService(new ColetaAgregadosOptions());
        var lote = servico.Preparar(Agora, Continuidade(), Its());

        Assert.Equal(2, lote.Deltas.Count);
        var continuidade = lote.Deltas.Single(
            d => d.Fonte == ColetaFontes.Continuidade);
        Assert.Equal(DateTimeOffset.Parse("2026-12-24T13:00:00Z"),
            continuidade.HoraUtc);
        Assert.Equal(100, continuidade.Contadores["ciclos_observados"]);
        Assert.Equal(6000, continuidade.Contadores["funil_entrada_bruta"]);
        Assert.Equal(31, continuidade.Contadores["heranca_acertou"]);
        // Medidor e foto do instante, nao entra como contador.
        Assert.Equal(900, continuidade.Medidores["veiculos"]);
        Assert.Equal(12, continuidade.Medidores["ausentes_acima_300s"]);
        Assert.False(continuidade.Contadores.ContainsKey("veiculos"));

        var its = lote.Deltas.Single(d => d.Fonte == ColetaFontes.ItsDirecionada);
        Assert.Equal(20, its.Contadores["consultas_http"]);
        Assert.Equal(3, its.Contadores["ponte_correta"]);
        Assert.Equal(451, its.Contadores["controle_distancia_soma_metros"]);
        Assert.Equal(10, its.Contadores["estrato_sumiu_61_120_consultados"]);
        Assert.Equal(8, its.Contadores["estrato_sem_sentido_acima_300_elegiveis"]);
        Assert.Equal(18, its.Contadores["provider_zirix_ok"]);
        Assert.Equal(2, its.Medidores["pontes_pendentes"]);
        Assert.Equal(6, its.Contadores["ponte_segura"]);
        Assert.Equal(4, its.Contadores["ponte_segura_correta"]);
        Assert.Equal(1, its.Contadores["ponte_segura_errada"]);
        Assert.Equal(1, its.Contadores["ponte_segura_sem_retorno"]);
        Assert.Equal(2, its.Contadores["ponte_segura_recusada_sentido"]);
        Assert.Equal(2, its.Medidores["ponte_segura_pendentes"]);
        Assert.Equal(0, its.Medidores["pausado_fallback"]);
        Assert.Equal(10, its.Contadores["pe_g_duracao_acima_300_entradas"]);
        Assert.Equal(2, its.Contadores["pe_g_duracao_acima_300_errada_sentido"]);
        Assert.Equal(6, its.Contadores["pe_s_idade_sentido_acima_90_entradas"]);
        Assert.Equal(2, its.Contadores["pe_s_idade_sentido_acima_90_sem_retorno"]);
    }

    [Fact]
    public void SegundoFlushGravaSoADiferenca()
    {
        var servico = new ColetaAgregadosService(new ColetaAgregadosOptions());
        servico.Confirmar(servico.Preparar(Agora, Continuidade(), Its()), Agora);

        var lote = servico.Preparar(Agora.AddMinutes(1),
            Continuidade(ciclos: 112, sumiu: 13, recuperados: 7),
            Its(consultas: 26, ponteCorreta: 5));
        var continuidade = lote.Deltas.Single(
            d => d.Fonte == ColetaFontes.Continuidade);
        Assert.Equal(12, continuidade.Contadores["ciclos_observados"]);
        Assert.Equal(3, continuidade.Contadores["sumiu_da_fonte"]);
        // Contador parado nao ocupa espaco no delta.
        Assert.False(continuidade.Contadores.ContainsKey("recuperados"));
        var its = lote.Deltas.Single(d => d.Fonte == ColetaFontes.ItsDirecionada);
        Assert.Equal(6, its.Contadores["consultas_http"]);
        Assert.Equal(2, its.Contadores["ponte_correta"]);
        Assert.Equal(2, servico.Estado().TotalFlushes + 1);
    }

    [Fact]
    public void FalhaSemConfirmarNaoPerdeDelta()
    {
        var servico = new ColetaAgregadosService(new ColetaAgregadosOptions());
        servico.Confirmar(servico.Preparar(Agora, Continuidade(), Its()), Agora);
        // Flush que falhou: preparado, nao confirmado.
        _ = servico.Preparar(Agora.AddMinutes(1),
            Continuidade(ciclos: 110), Its(consultas: 24));
        var lote = servico.Preparar(Agora.AddMinutes(2),
            Continuidade(ciclos: 125), Its(consultas: 30));
        Assert.Equal(25, lote.Deltas.Single(
            d => d.Fonte == ColetaFontes.Continuidade)
            .Contadores["ciclos_observados"]);
        Assert.Equal(10, lote.Deltas.Single(
            d => d.Fonte == ColetaFontes.ItsDirecionada)
            .Contadores["consultas_http"]);
    }

    [Fact]
    public void FonteInativaNaoGravaNemAvancaBase()
    {
        var servico = new ColetaAgregadosService(new ColetaAgregadosOptions());
        var lote = servico.Preparar(Agora,
            Continuidade(ativo: false), Its(ativo: false));
        Assert.Empty(lote.Deltas);
        servico.Confirmar(lote, Agora);

        var depois = servico.Preparar(Agora.AddMinutes(1), Continuidade(), null);
        var delta = Assert.Single(depois.Deltas);
        Assert.Equal(ColetaFontes.Continuidade, delta.Fonte);
        Assert.Equal(100, delta.Contadores["ciclos_observados"]);
    }

    [Fact]
    public void MesclaSomaContadorEMantemMaximoDoMedidor()
    {
        var contadores = ColetaAgregadosService.MesclarContadores(
            new Dictionary<string, long> { ["a"] = 5, ["b"] = 1 },
            new Dictionary<string, long> { ["a"] = 3, ["c"] = 2 });
        Assert.Equal(8, contadores["a"]);
        Assert.Equal(1, contadores["b"]);
        Assert.Equal(2, contadores["c"]);

        var medidores = ColetaAgregadosService.MesclarMedidores(
            new Dictionary<string, long> { ["veiculos"] = 900 },
            new Dictionary<string, long> { ["veiculos"] = 850, ["pontes"] = 2 });
        Assert.Equal(900, medidores["veiculos"]);
        Assert.Equal(2, medidores["pontes"]);
    }

    [Fact]
    public void PausaFallbackViraMedidorDaHora()
    {
        var servico = new ColetaAgregadosService(new ColetaAgregadosOptions());
        var lote = servico.Preparar(Agora, null, Its(pausadoFallback: true));
        Assert.Equal(1, Assert.Single(lote.Deltas).Medidores["pausado_fallback"]);
    }

    [Fact]
    public void OpcoesInvalidasDesligamSoAPersistencia()
    {
        Assert.True(new ColetaAgregadosOptions().Valid());
        Assert.False(new ColetaAgregadosOptions { FlushSegundos = 5 }.Valid());
        Assert.False(new ColetaAgregadosOptions { FlushSegundos = 3600 }.Valid());
        Assert.False(new ColetaAgregadosOptions { RetencaoDias = 3650 }.Valid());
        var servico = new ColetaAgregadosService(
            new ColetaAgregadosOptions { Enabled = false });
        Assert.False(servico.Ativo);
    }

    [Fact]
    public void JanelasAcumuladoUsaMesmosCamposSemInstantaneo()
    {
        var fontes = new[]
        {
            new ColetaFonteResumo(ColetaFontes.Continuidade, 30,
                Agora.AddDays(-2), Agora,
                new Dictionary<string, long>
                {
                    ["ciclos_observados"] = 1000, ["sumiu_da_fonte"] = 90,
                    ["recuperados"] = 70, ["funil_entrada_bruta"] = 60000,
                    ["heranca_acertou"] = 300,
                },
                new Dictionary<string, long> { ["veiculos"] = 950 }),
            new ColetaFonteResumo(ColetaFontes.ItsDirecionada, 30,
                Agora.AddDays(-2), Agora,
                new Dictionary<string, long>
                {
                    ["consultas_http"] = 200, ["ponte_correta"] = 40,
                    ["ponte_errada"] = 5, ["achado_nao_confirmado"] = 55,
                    ["estrato_sumiu_61_120_elegiveis"] = 300,
                    ["estrato_sumiu_61_120_consultados"] = 100,
                    ["provider_zirix_ok"] = 180,
                    ["pe_g_duracao_acima_300_entradas"] = 10,
                    ["pe_g_duracao_acima_300_correta"] = 4,
                    ["pe_g_duracao_acima_300_errada"] = 2,
                    ["pe_g_duracao_acima_300_errada_sentido"] = 2,
                    ["pe_g_duracao_acima_300_sem_retorno"] = 3,
                    ["pe_x_fora_do_catalogo_entradas"] = 99,
                },
                new Dictionary<string, long> { ["pontes_pendentes"] = 4 }),
        };
        var janelas = ContinuidadeJanelasDto.De(
            Agora.AddHours(-3), null, null, fontes, Agora);

        Assert.Equal(Agora.AddHours(-3), janelas.Processo.InicioEm);
        var acumulado = Assert.IsType<ContinuidadeJanelaAcumuladoDto>(
            janelas.Acumulado);
        Assert.Equal(Agora.AddDays(-2), acumulado.DesdeEm);
        Assert.Equal(Agora, acumulado.UltimoFlushEm);
        Assert.Equal(1000, acumulado.MemoriaVeiculo!.CiclosObservados);
        Assert.Equal(90, acumulado.MemoriaVeiculo.SumiuDaFonte);
        Assert.Equal(60000, acumulado.MemoriaVeiculo.Funil!.EntradaBruta);
        // Instantaneo nao acumula.
        Assert.Equal(0, acumulado.MemoriaVeiculo.Veiculos);
        Assert.Equal(0, acumulado.MemoriaVeiculo.AusentesAcima300s);
        Assert.Equal(200, acumulado.ItsDirecionada!.ConsultasHttp);
        Assert.Equal(40, acumulado.ItsDirecionada.PonteCorreta);
        Assert.Equal(55, acumulado.ItsDirecionada.AchadoNaoConfirmado);
        Assert.Equal(0, acumulado.ItsDirecionada.PontesPendentes);
        var estrato = Assert.Single(acumulado.ItsDirecionada.Estratos);
        Assert.Equal(("sumiu", "61-120", 300L, 100L),
            (estrato.Tipo, estrato.Faixa, estrato.Elegiveis,
                estrato.Consultados));
        Assert.Equal(180, acumulado.ItsDirecionada.ProvidersStatus["zirix=ok"]);
        var ponteEstrato = Assert.Single(
            acumulado.ItsDirecionada.PonteEstratos!);
        Assert.Equal(("geral", "duracao", "acima_300"),
            (ponteEstrato.Escopo, ponteEstrato.Dimensao, ponteEstrato.Valor));
        Assert.Equal(6, ponteEstrato.Julgadas);
        Assert.Equal(9, ponteEstrato.Desfechos);
        Assert.Equal(1, ponteEstrato.Pendentes);
        Assert.Equal(33.3, ponteEstrato.DivergenciaPercentual);
        Assert.Equal(33.3, ponteEstrato.SemRetornoPercentual);

        // Sem nada gravado, acumulado e nulo, nunca zero enganoso.
        Assert.Null(ContinuidadeJanelasDto.De(
            Agora, null, null, [], null).Acumulado);
    }

    [Fact]
    public void SanitizarLimitaChaveDeProvider()
    {
        Assert.Equal("zirix_ok", ColetaAgregadosService.Sanitizar("zirix=ok"));
        Assert.Equal("acima_300", ColetaAgregadosService.Sanitizar(">300"));
        Assert.True(ColetaAgregadosService.Sanitizar(
            new string('x', 200)).Length <= 48);
    }
}
