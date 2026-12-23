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
        // Janela de 2026-10-28 a 2026-12-22: 56 dias, 8 semanas.
        Assert.Null(JaePerfil.Validar(Importacao(Celula()),
            new DateOnly(2026, 12, 23)));
    }

    [Fact]
    public void JanelaForaDaMovelRecenteNaoImporta()
    {
        var hoje = new DateOnly(2026, 12, 23);
        // 3 meses (91 dias) mistura sazonalidade: fora da janela
        // móvel de 8 a 12 semanas.
        Assert.NotNull(JaePerfil.Validar(new JaeImportacao(
            new DateOnly(2026, 9, 23), new DateOnly(2026, 12, 22),
            [Celula(dias: 60)]), hoje));
        // Curta demais deixa fim de semana sem amostra.
        Assert.NotNull(JaePerfil.Validar(new JaeImportacao(
            new DateOnly(2026, 11, 23), new DateOnly(2026, 12, 22),
            [Celula(dias: 20)]), hoje));
        // Fim no futuro e fim velho também não são janela recente.
        Assert.NotNull(JaePerfil.Validar(new JaeImportacao(
            new DateOnly(2026, 10, 30), new DateOnly(2026, 12, 24),
            [Celula()]), hoje));
        Assert.NotNull(JaePerfil.Validar(new JaeImportacao(
            new DateOnly(2026, 9, 1), new DateOnly(2026, 10, 26),
            [Celula()]), hoje));
        // 12 semanas fechando ontem passa.
        Assert.Null(JaePerfil.Validar(new JaeImportacao(
            new DateOnly(2026, 9, 30), new DateOnly(2026, 12, 22),
            [Celula(dias: 60)]), hoje));
    }

    [Fact]
    public void ImportacaoInvalidaNaoSubstituiAnterior()
    {
        Assert.NotNull(JaePerfil.Validar(Importacao(), new DateOnly(2026, 12, 23)));
        Assert.NotNull(JaePerfil.Validar(Importacao(Celula(tipoDia: "util2")), new DateOnly(2026, 12, 23)));
        Assert.NotNull(JaePerfil.Validar(Importacao(Celula(hora: 24)), new DateOnly(2026, 12, 23)));
        Assert.NotNull(JaePerfil.Validar(Importacao(Celula(passageiros: -1)), new DateOnly(2026, 12, 23)));
        Assert.NotNull(JaePerfil.Validar(Importacao(Celula(), Celula()), new DateOnly(2026, 12, 23)));
        // Texto maior que a coluna da tabela é 400 na validação,
        // não 500 no COPY.
        Assert.NotNull(JaePerfil.Validar(Importacao(
            Celula(servico: new string('8', 33))),
            new DateOnly(2026, 12, 23)));
        Assert.NotNull(JaePerfil.Validar(Importacao(
            new JaeCelula("838", "Ônibus", new string('a', 257),
                "Ida", "util", 7, 1, 1)), new DateOnly(2026, 12, 23)));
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
    public void FaixaMovimentoUsaLimiarAbsolutoDoModal()
    {
        // Mesmos embarques por viagem, faixas diferentes por modal:
        // a régua é absoluta e congelada, não relativa à linha.
        Assert.Equal("pouco_movimento", JaePerfil.FaixaMovimento("Ônibus", 10));
        Assert.Equal("moderado_movimento", JaePerfil.FaixaMovimento("Ônibus", 30));
        Assert.Equal("muito_movimento", JaePerfil.FaixaMovimento("Ônibus", 50));
        Assert.Equal("pouco_movimento", JaePerfil.FaixaMovimento("BRT", 25));
        Assert.Equal("muito_movimento", JaePerfil.FaixaMovimento("Van", 25));
        Assert.Equal("pouco_movimento", JaePerfil.FaixaMovimento("VLT", 50));
        // Modal sem limiar calibrado não ganha faixa chutada.
        Assert.Null(JaePerfil.FaixaMovimento("Barca", 50));
        Assert.NotEmpty(JaePerfil.LimiaresVersao);
    }

    [Fact]
    public void IndiceExigeViagensNasMesmasDatas()
    {
        // Sem viagens nas datas da janela: só embarques, sem índice
        // nem faixa relativa ao pico da própria linha.
        var sem = JaePerfil.AvaliarIndice("Ônibus", "util", 200, null, 37);
        Assert.Null(sem.FaixaMovimento);
        Assert.Null(sem.EmbarquesPorViagem);
        Assert.Equal("sem_viagens_mesmas_datas", sem.MotivoSemIndice);
        // Feriado não tem viagens classificadas por feriado no GPS.
        var feriado = JaePerfil.AvaliarIndice("Ônibus", "feriado", 200,
            new JaeViagensCelula("feriado", 7, 500, 3), 3);
        Assert.Null(feriado.FaixaMovimento);
        Assert.Equal("sem_viagens_mesmas_datas", feriado.MotivoSemIndice);
    }

    [Fact]
    public void AmostraMinimaEhTotalDeViagensEDiasDoTipo()
    {
        // Linha rara de sábado: 3 dias e 21 viagens no total fecha
        // a amostra mesmo com menos de 3 viagens por hora.
        var sabado = JaePerfil.AvaliarIndice("Ônibus", "sabado", 14,
            new JaeViagensCelula("sabado", 7, 21, 3), 4);
        Assert.Equal("pouco_movimento", sabado.FaixaMovimento);
        Assert.Equal(7, sabado.ViagensPorHora);
        // Total abaixo do mínimo ou dias abaixo do mínimo: sem faixa.
        var poucas = JaePerfil.AvaliarIndice("Ônibus", "util", 200,
            new JaeViagensCelula("util", 7, 19, 30), 37);
        Assert.Equal("amostra_insuficiente", poucas.MotivoSemIndice);
        var poucosDias = JaePerfil.AvaliarIndice("Ônibus", "domingo", 200,
            new JaeViagensCelula("domingo", 7, 100, 2), 8);
        Assert.Equal("amostra_insuficiente", poucosDias.MotivoSemIndice);
    }

    [Fact]
    public void CoberturaGpsBaixaEscondeIndice()
    {
        // Viagens em só 10 das 37 datas úteis da janela: o
        // denominador encolhido inventaria muito movimento.
        var baixa = JaePerfil.AvaliarIndice("Ônibus", "util", 200,
            new JaeViagensCelula("util", 7, 500, 10), 37);
        Assert.Null(baixa.FaixaMovimento);
        Assert.Null(baixa.EmbarquesPorViagem);
        Assert.Equal("cobertura_gps_baixa", baixa.MotivoSemIndice);
        Assert.True(baixa.CoberturaGps < JaePerfil.CoberturaMinimaGps);
    }

    [Fact]
    public void MovimentoCruzaEmbarquesComViagensDasMesmasDatas()
    {
        var janela = new JaeJanela(new DateOnly(2026, 10, 28),
            new DateOnly(2026, 12, 22), DateTimeOffset.UtcNow);
        // 185 viagens em 37 datas úteis da janela = 5 viagens/hora.
        var resposta = JaeLotacaoResposta.De("838",
            [Celula(), Celula(sentido: "Volta", passageiros: 3700)],
            new Dictionary<(string, int), JaeViagensCelula>
            {
                [("util", 7)] = new("util", 7, 185, 37)
            },
            janela);
        var util = resposta.TiposDia.Single(t => t.TipoDia == "util");
        var sete = util.Horas.Single(h => h.Hora == 7);
        // (3700 + 3700) / 37 dias = 200 embarques/dia; 200 / 5 viagens.
        Assert.Equal(200, sete.EmbarquesDia);
        Assert.Equal(5, sete.ViagensPorHora);
        Assert.Equal(40, sete.EmbarquesPorViagem);
        Assert.Equal("moderado_movimento", sete.FaixaMovimento);
        // Nome antigo segue para cliente anterior.
        Assert.Equal("moderado", sete.Faixa);
        Assert.Equal(1, sete.CoberturaGps);
        Assert.Equal(185, sete.AmostraViagens);
        Assert.Null(sete.MotivoSemIndice);
        Assert.Equal("movimento", resposta.Base);
        Assert.Equal(JaePerfil.LimiaresVersao, resposta.LimiaresVersao);
        Assert.Equal(56, resposta.JanelaDias);
        Assert.True(resposta.AceitaJaeInferido);
        Assert.Equal(24, util.Horas.Count);
        // Hora sem célula é medindo, sem número nem faixa inventados.
        var tres = util.Horas.Single(h => h.Hora == 3);
        Assert.True(tres.Medindo);
        Assert.Null(tres.EmbarquesDia);
        Assert.Null(tres.FaixaMovimento);
    }

    [Fact]
    public void SemViagensNasDatasMostraSoEmbarques()
    {
        var janela = new JaeJanela(new DateOnly(2026, 10, 28),
            new DateOnly(2026, 12, 22), DateTimeOffset.UtcNow);
        var resposta = JaeLotacaoResposta.De("838", [Celula()],
            new Dictionary<(string, int), JaeViagensCelula>(), janela);
        var sete = resposta.TiposDia.Single(t => t.TipoDia == "util")
            .Horas.Single(h => h.Hora == 7);
        Assert.Equal(100, sete.EmbarquesDia);
        Assert.Null(sete.EmbarquesPorViagem);
        Assert.Null(sete.FaixaMovimento);
        Assert.Null(sete.Faixa);
        Assert.Equal("sem_viagens_mesmas_datas", sete.MotivoSemIndice);
        Assert.Equal("embarques", resposta.Base);
    }

    [Fact]
    public void CoberturaAdminResumeJanelaIdadeECelulasSemViagens()
    {
        var janela = new JaeJanela(new DateOnly(2026, 9, 23),
            new DateOnly(2026, 12, 22), DateTimeOffset.UtcNow);
        var resposta = JaeCoberturaResposta.De(janela,
            [new JaeCoberturaCelulas("Ônibus", "util", 100, 40, 10, 60)],
            new JaeCoberturaGps(new DateOnly(2026, 12, 20),
                new DateOnly(2026, 12, 23), 3, 500),
            new DateOnly(2026, 12, 23));
        Assert.Equal(91, resposta.JanelaDias);
        Assert.Equal(1, resposta.IdadeJanelaDias);
        // Perfil de 3 meses vigente fica marcado fora da janela móvel.
        Assert.False(resposta.JanelaMovelValida);
        Assert.Equal(100, resposta.Celulas);
        Assert.Equal(60, resposta.CelulasSemViagens);
        Assert.Equal(10, resposta.CelulasComIndice);
        Assert.Equal(3, resposta.Gps.DatasNaJanela);
        Assert.Equal(JaePerfil.LimiaresVersao, resposta.LimiaresVersao);
        // Sem importação, estrutura vazia em vez de erro.
        var vazia = JaeCoberturaResposta.De(null, [],
            new JaeCoberturaGps(null, null, 0, 0),
            new DateOnly(2026, 12, 23));
        Assert.Null(vazia.JanelaInicio);
        Assert.Equal(0, vazia.Celulas);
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
            new Dictionary<(string, int), JaeViagensCelula>
            {
                [("util", 7)] = new("util", 7, 185, 37)
            },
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
        Assert.Equal("moderado_movimento", sete.FaixaMovimento);
        Assert.Equal("moderado", sete.NivelLotacao);
        Assert.Equal("movimento", perfil.Base);
        Assert.True(perfil.AceitaJaeInferido);
        Assert.Equal(37, sete.AmostraDias);
        Assert.False(sete.Medindo);
    }

    [Fact]
    public void CombinaMesmoServicoEntreOnibusEBrt()
    {
        static JaeCelula C(string modo, string descricao, long pass) =>
            new("67", modo, descricao, "Ida", "util", 7, pass, 60);
        // Alimentadora cadastrada como ônibus: o perfil real vem
        // como BRT e o modo ônibus é resíduo de 2 embarques.
        var combinadas = JaePerfil.CombinarCelulasLinha(
            "Terminal Campo Grande - Terminal Deodoro",
            [C("Ônibus", "Terminal Campo Grande - Terminal Deodoro", 2)],
            [C("BRT", "Terminal Campo Grande - Terminal Deodoro", 42630)]);
        Assert.Equal(42632, combinadas.Sum(c => c.Passageiros));
        // Sem célula do modal do cadastro, o outro modo entra se a
        // descrição casa com o nome da linha (ESP01).
        var esp = JaePerfil.CombinarCelulasLinha(
            "Galeão - Terminal Gentileza", [],
            [new JaeCelula("ESP01", "BRT", "Galeão - Terminal Gentileza",
                "Ida", "util", 7, 2666, 60)]);
        Assert.Single(esp);
        // Código igual com descrição diferente é outra linha:
        // BRT 10 não pega o perfil do ônibus 010.
        var brt10 = JaePerfil.CombinarCelulasLinha(
            "Santa Cruz - Terminal Alvorada", [],
            [new JaeCelula("010", "Ônibus",
                "Bairro de Fátima - Central do Brasil",
                "Ida", "util", 7, 1000, 60)]);
        Assert.Empty(brt10);
        // Com célula do modal, descrição diferente do outro modo
        // também fica fora, mesmo casando com o nome da linha.
        var outra = JaePerfil.CombinarCelulasLinha(
            "Santa Cruz - Terminal Alvorada",
            [C("BRT", "Santa Cruz - Salvador Allende", 3)],
            [C("Ônibus", "Santa Cruz - Terminal Alvorada", 1000)]);
        Assert.Equal(3, outra.Sum(c => c.Passageiros));
    }
}
