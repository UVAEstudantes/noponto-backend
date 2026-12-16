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
            "sugestao", "Mapa mais rapido", "Onibus nao passou",
            "1.6.0-beta", "android", "linha 855, parada A",
            ModeloAparelho: "Redmi Note 10 Pro", VersaoSistema: "Android 13",
            BateriaPercentual: 23, BateriaCarregando: false,
            ModoEconomiaBateria: true, TipoRede: "wifi",
            UltimaFuncionalidade: "mapa", FluxoLogs: "abriu mapa; tocou parada",
            PermissaoNotificacao: "concedida", Tema: "escuro",
            EscalaFonte: 1.15, TamanhoTela: "1080x2400");
        Assert.Empty(ReportesService.Validar(pedido));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidacaoRejeitaTituloVazio(string? titulo)
    {
        var pedido = new CriarReporteRequest(null, titulo, "Descricao", null, null, null);
        Assert.NotEmpty(ReportesService.Validar(pedido));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidacaoRejeitaTextoVazio(string? texto)
    {
        var pedido = new CriarReporteRequest(null, "Titulo", texto, null, null, null);
        Assert.NotEmpty(ReportesService.Validar(pedido));
    }

    [Fact]
    public void ValidacaoRejeitaCamposAcimaDoLimite()
    {
        var pedido = new CriarReporteRequest(
            "problema", new string('a', 121), new string('b', 1001),
            new string('c', 41), new string('d', 41), new string('e', 501),
            ModeloAparelho: new string('f', 81), VersaoSistema: new string('g', 41),
            BateriaPercentual: 101, TipoRede: "satelite",
            UltimaFuncionalidade: new string('h', 121),
            FluxoLogs: new string('i', 4001),
            PermissaoNotificacao: new string('j', 31), Tema: "azul",
            EscalaFonte: 4, TamanhoTela: new string('k', 31));
        Assert.Equal(15, ReportesService.Validar(pedido).Count);
    }

    [Theory]
    [InlineData("problema", true)]
    [InlineData("SUGESTAO", true)]
    [InlineData(" outro ", true)]
    [InlineData("elogio", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TipoValidoSomenteOsTres(string? tipo, bool esperado) =>
        Assert.Equal(esperado, ReportesService.TipoValido(tipo));

    [Fact]
    public void ValidacaoRejeitaTipoInvalido()
    {
        var pedido = new CriarReporteRequest(
            "elogio", "Titulo", "Descricao", null, null, null);
        Assert.NotEmpty(ReportesService.Validar(pedido));
    }

    [Theory]
    [InlineData(null, "problema")]
    [InlineData("", "problema")]
    [InlineData(" SUGESTAO ", "sugestao")]
    [InlineData("outro", "outro")]
    public void NormalizarTipoAplicaPadrao(string? tipo, string esperado) =>
        Assert.Equal(esperado, ReportesService.NormalizarTipo(tipo));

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
            new CriarReporteRequest(null, "Titulo", "Problema", null, null, null));
        Assert.Null(criado);
        Assert.NotEmpty(erros);
    }

    [Fact]
    public void ValidacaoRejeitaInstalacaoInvalida()
    {
        var pedido = new CriarReporteRequest(
            "problema", "Titulo", "Descricao", null, null, null, "nao-e-uuid");
        Assert.NotEmpty(ReportesService.Validar(pedido));
        var valido = pedido with { InstalacaoId = Guid.NewGuid().ToString() };
        Assert.Empty(ReportesService.Validar(valido));
    }

    [Fact]
    public void InstalacoesDevParseiaListaSeparadaPorVirgula()
    {
        var a = Guid.NewGuid();
        var opcoes = new ReportesOptions { InstalacoesDev = $"{a}, invalido, {a}" };
        Assert.Equal([a], opcoes.InstalacoesDevValidas());
        Assert.Empty(new ReportesOptions().InstalacoesDevValidas());
    }
}
