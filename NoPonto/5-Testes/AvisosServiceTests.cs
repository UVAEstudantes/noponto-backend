using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using NoPonto.Application.Avisos;
using NoPonto.Application.DTOs.Avisos;
using Xunit;

namespace NoPonto.Tests;

public sealed class AvisosServiceTests
{
    private static readonly DateTimeOffset Agora = new(2026, 12, 15, 18, 0, 0, TimeSpan.Zero);

    private static AvisoOptions Aviso(string id, DateTimeOffset? inicio = null, DateTimeOffset? fim = null) =>
        new() { Id = id, Titulo = "Titulo", Inicio = inicio, Fim = fim };

    [Fact]
    public void FiltroMantemSomenteAvisosNaJanelaDeValidade()
    {
        var avisos = new[]
        {
            Aviso("vigente", Agora.AddDays(-1), Agora.AddDays(1)),
            Aviso("futuro", Agora.AddDays(1)),
            Aviso("vencido", fim: Agora.AddDays(-1)),
            Aviso("sem-janela"),
            new AvisoOptions { Id = "", Titulo = "Sem id" },
        };

        var ativos = AvisosService.FiltrarAtivos(avisos, Agora).Select(a => a.Id).ToList();

        Assert.Equal(["vigente", "sem-janela"], ativos);
    }

    [Fact]
    public async Task VersaoLeConfiguracaoComPadroesVazios()
    {
        var configuracao = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AppVersao:VersaoRecente"] = "1.2.0",
                ["AppVersao:UrlAtualizacao"] = "https://exemplo.invalid/app.apk",
            })
            .Build();
        var opcoes = new AppVersaoOptions();
        configuracao.GetSection(AppVersaoOptions.Section).Bind(opcoes);

        var servico = new AvisosService(
            Options.Create(opcoes),
            Options.Create(new List<AvisoOptions>()),
            TimeProvider.System);
        var versao = servico.ObterVersao();

        Assert.Equal("1.2.0", versao.VersaoRecente);
        Assert.Equal(string.Empty, versao.VersaoMinimaSuportada);
        Assert.Equal("https://exemplo.invalid/app.apk", versao.UrlAtualizacao);
        Assert.Empty(await servico.ListarAtivosAsync());
    }

    [Fact]
    public void ValidacaoAceitaAvisoCompleto()
    {
        var erros = AvisosService.Validar(new CriarAvisoRequest(
            "manutencao", "Titulo", "Mensagem", "https://exemplo.invalid",
            "importante", Agora, Agora.AddDays(1), EnviarPush: true));
        Assert.Empty(erros);
    }

    [Fact]
    public void ValidacaoRejeitaCamposInvalidos()
    {
        var erros = AvisosService.Validar(new CriarAvisoRequest(
            null, "", new string('x', 501), "nao-e-url", "urgente",
            Agora.AddDays(1), Agora));
        Assert.Equal(5, erros.Count);
    }
}
