using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NoPonto.API.Middlewares;
using Xunit;

namespace NoPonto.Tests;

public sealed class ChaveAdminMiddlewareTests
{
    private const string Chave = "chave-de-teste-com-mais-de-32-caracteres";

    private static (ChaveAdminMiddleware Middleware, Func<bool> ChamouProximo) Criar(string? chaveConfigurada)
    {
        var chamou = false;
        var configuracao = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Seguranca:CHAVE_ADMIN"] = chaveConfigurada,
            })
            .Build();
        var middleware = new ChaveAdminMiddleware(
            _ => { chamou = true; return Task.CompletedTask; },
            configuracao,
            NullLogger<ChaveAdminMiddleware>.Instance);
        return (middleware, () => chamou);
    }

    private static DefaultHttpContext Contexto(string metodo, string rota, string? chave = null)
    {
        var contexto = new DefaultHttpContext();
        contexto.Request.Method = metodo;
        contexto.Request.Path = rota;
        if (chave is not null)
            contexto.Request.Headers[ChaveAdminMiddleware.HeaderChave] = chave;
        contexto.Response.Body = new MemoryStream();
        return contexto;
    }

    [Theory]
    [InlineData("GET", "/admin/dashboard", true)]
    [InlineData("POST", "/admin/sistema/containers/api/restart", true)]
    [InlineData("PUT", "/tarifas/modais/00000000-0000-0000-0000-000000000000", true)]
    [InlineData("POST", "/formas-pagamento", true)]
    [InlineData("DELETE", "/linhas/00000000-0000-0000-0000-000000000000/formas-pagamento/1", true)]
    [InlineData("POST", "/pois/popular", true)]
    [InlineData("GET", "/tarifas/resolver", false)]
    [InlineData("GET", "/formas-pagamento", false)]
    [InlineData("GET", "/pois", false)]
    [InlineData("POST", "/radar/instalacoes", false)]
    [InlineData("GET", "/linhas", false)]
    public void ClassificaRotasAdministrativas(string metodo, string rota, bool esperado) =>
        Assert.Equal(esperado, RotasAdministrativas.ExigeChaveAdmin(metodo, rota));

    [Fact]
    public async Task RotaPublicaPassaSemChave()
    {
        var (middleware, chamou) = Criar(Chave);
        var contexto = Contexto("GET", "/linhas");
        await middleware.InvokeAsync(contexto);
        Assert.True(chamou());
    }

    [Fact]
    public async Task RotaAdminComChaveValidaPassa()
    {
        var (middleware, chamou) = Criar(Chave);
        var contexto = Contexto("POST", "/admin/ml/retreinar", Chave);
        await middleware.InvokeAsync(contexto);
        Assert.True(chamou());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("chave-errada-com-mais-de-32-caracteres-aqui")]
    public async Task RotaAdminSemChaveValidaRetorna401(string? chave)
    {
        var (middleware, chamou) = Criar(Chave);
        var contexto = Contexto("POST", "/admin/ml/retreinar", chave);
        await middleware.InvokeAsync(contexto);
        Assert.False(chamou());
        Assert.Equal(StatusCodes.Status401Unauthorized, contexto.Response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("curta")]
    public async Task SemChaveConfiguradaFalhaFechadaCom503(string? chaveConfigurada)
    {
        var (middleware, chamou) = Criar(chaveConfigurada);
        var contexto = Contexto("GET", "/admin/dashboard", Chave);
        await middleware.InvokeAsync(contexto);
        Assert.False(chamou());
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, contexto.Response.StatusCode);
    }
}
