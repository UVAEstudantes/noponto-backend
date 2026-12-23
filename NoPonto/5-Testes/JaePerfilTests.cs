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
    }

    [Fact]
    public void EstacaoBrtEhServicoNaoNumericoDoBrt()
    {
        Assert.True(JaePerfil.EhEstacaoBrt("BRT", "TBTIG"));
        Assert.False(JaePerfil.EhEstacaoBrt("BRT", "67"));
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
    }
}
