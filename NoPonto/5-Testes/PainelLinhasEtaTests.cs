using NoPonto.Application.GPS;
using NoPonto.Application.Painel;
using Xunit;

namespace NoPonto.Tests;

public sealed class PainelLinhasEtaTests
{
    private static EtaShadowCelula Celula(
        string linha, long capturadas, long semPrevisao, long fechadas,
        double somaErroAbsolutoSegundos) => new(
        "atual", linha, "5-10", "util", "manha",
        capturadas, semPrevisao, fechadas, 0,
        0, somaErroAbsolutoSegundos, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    [Fact]
    public void AgrupaPorLinhaOrdenaPorCapturadasEMarcaSerie()
    {
        var celulas = new[]
        {
            Celula("838", capturadas: 10, semPrevisao: 2, fechadas: 8,
                somaErroAbsolutoSegundos: 8 * 120),
            Celula("838", capturadas: 5, semPrevisao: 1, fechadas: 4,
                somaErroAbsolutoSegundos: 4 * 60),
            Celula("SP805", capturadas: 30, semPrevisao: 0, fechadas: 0,
                somaErroAbsolutoSegundos: 0),
            Celula("", capturadas: 99, semPrevisao: 0, fechadas: 99,
                somaErroAbsolutoSegundos: 0),
        };

        var linhas = PainelLinhasEta.Agregar(celulas, busca: null, ["838", "855"]);
        Assert.Equal(2, linhas.Count);
        Assert.Equal("SP805", linhas[0].Codigo);
        Assert.False(linhas[0].SerieDisponivel);
        Assert.Null(linhas[0].ErroAbsolutoMedioMinutos);
        var linha838 = linhas[1];
        Assert.Equal(15, linha838.Capturadas);
        Assert.Equal(12, linha838.Fechadas);
        Assert.Equal(83.33, linha838.CoberturaPercentual);
        Assert.Equal(1.67, linha838.ErroAbsolutoMedioMinutos);
        Assert.True(linha838.SerieDisponivel);
    }

    [Fact]
    public void BuscaFiltraPorTrechoSemDiferenciarCaixa()
    {
        var celulas = new[]
        {
            Celula("838", 1, 0, 1, 60),
            Celula("SP805", 1, 0, 1, 60),
            Celula("855", 1, 0, 1, 60),
        };

        Assert.Equal("SP805",
            Assert.Single(PainelLinhasEta.Agregar(celulas, "sp8", [])).Codigo);
        Assert.Equal("838",
            Assert.Single(PainelLinhasEta.Agregar(celulas, " 838 ", [])).Codigo);
        Assert.Empty(PainelLinhasEta.Agregar(celulas, "999", []));
    }
}
