using NoPonto.Application.DTOs.Reportes;
using NoPonto.Application.Reportes;
using Xunit;

namespace NoPonto.Tests;

public sealed class ReportesServiceTests
{
    [Fact]
    public void ValidacaoAceitaReporteCompleto()
    {
        var pedido = new CriarReporteRequest(
            "Onibus nao passou", "usuario@exemplo.com", "1.6.0-beta", "android",
            "linha 855, parada A");
        Assert.Empty(ReportesService.Validar(pedido));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidacaoRejeitaTextoVazio(string? texto)
    {
        var pedido = new CriarReporteRequest(texto, null, null, null, null);
        Assert.NotEmpty(ReportesService.Validar(pedido));
    }

    [Fact]
    public void ValidacaoRejeitaCamposAcimaDoLimite()
    {
        var pedido = new CriarReporteRequest(
            new string('a', 1001), new string('b', 201), new string('c', 41),
            new string('d', 41), new string('e', 501));
        Assert.Equal(5, ReportesService.Validar(pedido).Count);
    }

    [Theory]
    [InlineData("novo", true)]
    [InlineData("LIDO", true)]
    [InlineData(" resolvido ", true)]
    [InlineData("fechado", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void EstadoValidoSomenteOsTres(string? estado, bool esperado) =>
        Assert.Equal(esperado, ReportesService.EstadoValido(estado));

    [Fact]
    public async Task CriarSemBancoRetornaErroSemLancar()
    {
        var servico = new ReportesService();
        var (criado, erros) = await servico.CriarAsync(
            new CriarReporteRequest("Problema", null, null, null, null));
        Assert.Null(criado);
        Assert.NotEmpty(erros);
    }
}
