using NoPonto.API.Controllers;
using NoPonto.Application.Jae;
using NoPonto.Data.Repositories;
using Xunit;

namespace NoPonto.Tests;

public sealed class JaePerfilTests
{
    private static JaeCelula Celula(string servico = "838", string modo = "Ônibus",
        string sentido = "Ida", string tipoDia = "util", int hora = 7,
        long passageiros = 3700, int dias = 37) =>
        new(servico, modo, "Descricao", sentido, tipoDia, hora, passageiros, dias);

    private static JaeImportacao Importacao(params JaeCelula[] perfil) =>
        new(new DateOnly(2026, 10, 28), new DateOnly(2026, 12, 22), perfil);

    [Fact]
    public void ImportacaoValidaPassa()
    {
        Assert.Null(JaePerfil.Validar(Importacao(Celula())));
    }

    [Fact]
    public void ImportacaoInvalidaNaoSubstituiAnterior()
    {
        Assert.NotNull(JaePerfil.Validar(Importacao()));
        Assert.NotNull(JaePerfil.Validar(Importacao(Celula(tipoDia: "util2"))));
        Assert.NotNull(JaePerfil.Validar(Importacao(Celula(hora: 24))));
        Assert.NotNull(JaePerfil.Validar(Importacao(Celula(passageiros: -1))));
        Assert.NotNull(JaePerfil.Validar(Importacao(Celula(), Celula())));
        // Texto maior que a coluna da tabela é 400 na validação,
        // não 500 no COPY.
        Assert.NotNull(JaePerfil.Validar(Importacao(
            Celula(servico: new string('8', 33)))));
        Assert.NotNull(JaePerfil.Validar(Importacao(
            new JaeCelula("838", "Ônibus", new string('a', 257),
                "Ida", "util", 7, 1, 1))));
    }

    [Fact]
    public void EstacaoBrtEhServicoNaoNumericoDoBrt()
    {
        Assert.True(JaePerfil.EhEstacaoBrt("BRT", "TBTIG"));
        Assert.True(JaePerfil.EhEstacaoBrt("BRT", "PCPTA"));
        Assert.False(JaePerfil.EhEstacaoBrt("BRT", "67"));
        Assert.False(JaePerfil.EhEstacaoBrt("BRT", "ESP01"));
        Assert.False(JaePerfil.EhEstacaoBrt("BRT", "SN908"));
        Assert.False(JaePerfil.EhEstacaoBrt("Ônibus", "SP864"));
    }

    [Fact]
    public void FaixaPorEmbarquesPorViagem()
    {
        Assert.Equal("tranquilo", JaePerfil.FaixaLotacao(10, 100, 100));
        Assert.Equal("moderado", JaePerfil.FaixaLotacao(20, 100, 100));
        Assert.Equal("movimentado", JaePerfil.FaixaLotacao(45, 100, 100));
        Assert.Equal("cheio", JaePerfil.FaixaLotacao(80, 100, 100));
    }

    [Fact]
    public void FaixaRelativaSemFrequencia()
    {
        Assert.Equal("tranquilo", JaePerfil.FaixaLotacao(null, 10, 100));
        Assert.Equal("cheio", JaePerfil.FaixaLotacao(null, 90, 100));
        Assert.Equal("tranquilo", JaePerfil.FaixaLotacao(null, 0, 0));
    }

    [Fact]
    public void LotacaoCruzaEmbarquesComFrequencia()
    {
        var janela = new JaeJanela(new DateOnly(2026, 10, 28),
            new DateOnly(2026, 12, 22), DateTimeOffset.UtcNow);
        var resposta = JaeLotacaoResposta.De("838",
            [Celula(), Celula(sentido: "Volta", passageiros: 3700)],
            new Dictionary<(string, int), double> { [("util", 7)] = 5 },
            janela);
        var util = resposta.TiposDia.Single(t => t.TipoDia == "util");
        var sete = util.Horas.Single(h => h.Hora == 7);
        // (3700 + 3700) / 37 dias = 200 embarques/dia; 200 / 5 viagens.
        Assert.Equal(200, sete.EmbarquesDia);
        Assert.Equal(40, sete.EmbarquesPorViagem);
        Assert.Equal("movimentado", sete.Faixa);
        Assert.Equal("frequencia", resposta.Base);
        Assert.True(resposta.AceitaJaeInferido);
        Assert.Equal(24, util.Horas.Count);
        // Hora sem célula é medindo, sem número nem faixa inventados.
        var tres = util.Horas.Single(h => h.Hora == 3);
        Assert.True(tres.Medindo);
        Assert.Null(tres.EmbarquesDia);
        Assert.Null(tres.Faixa);
    }

    [Fact]
    public void CasaEstacaoBrtPeloNomeDaParada()
    {
        var estacoes = new[]
        {
            ("TBTIG", "Terminal Intermodal Gentileza"),
            ("TCCUR", "Curicica"),
            ("TCPE1", "Penha I"),
            ("TCPE2", "Penha II"),
            ("TOTAL", "Terminal Alvorada - Arquiteto Jaime Lerner"),
            ("TLDEO", "Terminal de Integração Deodoro"),
            ("TCMPP", "Terminal Paulo da Portela (Madureira)"),
            ("TCMAD", "Madureira - Manaceia"),
            ("TCFAM", "Terminal Aroldo Melodia (Fundão)"),
        };
        Assert.Equal("TBTIG",
            JaePerfil.CasarEstacaoBrt("Terminal Gentileza", estacoes));
        Assert.Equal("TCCUR",
            JaePerfil.CasarEstacaoBrt("Estação Curicica", estacoes));
        Assert.Equal("TCPE2",
            JaePerfil.CasarEstacaoBrt("Penha 2", estacoes));
        Assert.Equal("TOTAL",
            JaePerfil.CasarEstacaoBrt("Alvorada", estacoes));
        // Nome real da parada de terminal traz a plataforma depois
        // de "::"; sem cortar o sufixo, o sentido que começa no
        // terminal ficava sem lotação (só frequência no gráfico).
        Assert.Equal("TOTAL", JaePerfil.CasarEstacaoBrt(
            "Terminal Alvorada :: Plataforma A10", estacoes));
        Assert.Equal("TLDEO", JaePerfil.CasarEstacaoBrt(
            "Terminal Deodoro :: Plataforma D4", estacoes));
        Assert.Equal("TCMPP", JaePerfil.CasarEstacaoBrt(
            "Terminal Paulo da Portela :: Plataforma A", estacoes));
        Assert.Equal("TCFAM", JaePerfil.CasarEstacaoBrt(
            "Terminal Aroldo Melodia :: Plataforma C", estacoes));
        Assert.Equal("TBTIG", JaePerfil.CasarEstacaoBrt(
            "Terminal Gentileza :: Plataforma G2", estacoes));
        // Ambíguo e desconhecido não atribuem estação.
        Assert.Null(JaePerfil.CasarEstacaoBrt("Penha", estacoes));
        Assert.Null(JaePerfil.CasarEstacaoBrt("Saara", estacoes));
    }

    [Fact]
    public void PerfilPorPadraoSegueContratoDaTela()
    {
        var janela = new JaeJanela(new DateOnly(2026, 10, 28),
            new DateOnly(2026, 12, 22), DateTimeOffset.UtcNow);
        var lotacao = JaeLotacaoResposta.De("838", [Celula()],
            new Dictionary<(string, int), double> { [("util", 7)] = 5 },
            janela);
        var padraoId = Guid.NewGuid();
        var perfil = JaePerfilLotacaoResposta.De(padraoId, null,
            new JaePadraoIdentidade("838", "Ônibus", null),
            "linha", null, lotacao, janela);
        Assert.Equal(padraoId, perfil.PadraoVersaoId);
        Assert.Equal("linha", perfil.Escopo);
        Assert.Equal(new DateOnly(2026, 12, 22), perfil.BaseAte);
        Assert.Equal(["util", "sabado", "domingo"],
            perfil.TiposDia.Select(t => t.TipoDia).ToArray());
        var sete = perfil.TiposDia[0].Horas.Single(h => h.Hora == 7);
        Assert.Equal(100, sete.EmbarquesPorHora);
        Assert.Equal(20, sete.EmbarquesPorViagem);
        Assert.Equal("moderado", sete.NivelLotacao);
        Assert.Equal(37, sete.AmostraDias);
        Assert.False(sete.Medindo);
    }
}
