using NoPonto.Application.Linhas;
using Xunit;

namespace NoPonto.Tests;

public sealed class LinhaApelidosTests
{
    [Theory]
    [InlineData("463", "454")]
    [InlineData("LECD153", "454")]
    [InlineData("lecd 153", "454")]
    [InlineData("439", "459")]
    [InlineData("222", "212")]
    [InlineData("LECD157", "826")]
    [InlineData("391", "SV391")]
    [InlineData("454", "454")]
    [InlineData("838", "838")]
    public void Resolver_CodigoAntigoApontaParaAtual(string entrada, string esperado)
        => Assert.Equal(esperado, LinhaApelidos.Resolver(entrada));

    [Fact]
    public void Busca_PorApelidoEncontraCodigoAtual()
    {
        Assert.Contains("454", LinhaApelidos.CodigosQueCasamComBusca("463"));
        Assert.Contains("826", LinhaApelidos.CodigosQueCasamComBusca("LECD157"));
        Assert.Empty(LinhaApelidos.CodigosQueCasamComBusca("9999"));
    }
}
