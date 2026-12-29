using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NoPonto.API.Configuration;
using NoPonto.API.Controllers;
using NoPonto.API.Middlewares;
using Xunit;

namespace NoPonto.Tests;

// Endpoints publicos de rotas para o app (/rotas), equivalentes aos
// do painel admin (/admin/rotas): mesmo controller base, sem chave
// de admin e com teto proprio por IP no limite de requisicoes.
public sealed class RotasPublicasTests
{
    private static string Prefixo(Type controller) =>
        controller.GetCustomAttributes(typeof(RouteAttribute), inherit: false)
            .Cast<RouteAttribute>().Single().Template!;

    [Fact]
    public void ControllersCompartilhamAcoesComPrefixosDistintos()
    {
        Assert.Equal("rotas", Prefixo(typeof(RotasController)));
        Assert.Equal("admin/rotas", Prefixo(typeof(AdminRotasController)));
        Assert.True(typeof(RotasControllerBase)
            .IsAssignableFrom(typeof(RotasController)));
        Assert.True(typeof(RotasControllerBase)
            .IsAssignableFrom(typeof(AdminRotasController)));
        // As tres acoes moram na base: adm e app nao divergem.
        foreach (var acao in new[] { "Lugares", "Direta", "DiretaProgressiva" })
            Assert.NotNull(typeof(RotasControllerBase).GetMethod(acao));
    }

    [Theory]
    [InlineData("GET", "/rotas/lugares", false)]
    [InlineData("POST", "/rotas/direta", false)]
    [InlineData("POST", "/rotas/direta/progressivo", false)]
    [InlineData("GET", "/admin/rotas/lugares", true)]
    [InlineData("POST", "/admin/rotas/direta", true)]
    [InlineData("POST", "/admin/rotas/direta/progressivo", true)]
    public void SoAdmExigeChaveAdmin(string metodo, string rota, bool esperado) =>
        Assert.Equal(esperado,
            RotasAdministrativas.ExigeChaveAdmin(metodo, rota));

    [Theory]
    [InlineData("GET", "/rotas/lugares", "lugares")]
    [InlineData("GET", "/rotas/lugares/", "lugares")]
    [InlineData("POST", "/rotas/direta", "calculo")]
    [InlineData("POST", "/rotas/direta/progressivo", "calculo")]
    [InlineData("GET", "/admin/rotas/lugares", null)]
    [InlineData("POST", "/admin/rotas/direta", null)]
    [InlineData("GET", "/rotas/direta", null)]
    [InlineData("POST", "/rotas/lugares", null)]
    [InlineData("GET", "/linhas", null)]
    public void TetoProprioSoNasRotasPublicas(
        string metodo, string rota, string? esperado)
    {
        var contexto = new DefaultHttpContext();
        contexto.Request.Method = metodo;
        contexto.Request.Path = rota;
        Assert.Equal(esperado,
            LimiteRequisicoes.TipoLimiteRotas(contexto.Request));
    }
}
