using Microsoft.Extensions.Configuration;
using NoPonto.API.Seguranca;
using Xunit;

namespace NoPonto.Tests;

public sealed class SessaoAdminTests
{
    private static SessaoAdmin Criar(string senha = "senha-de-teste-longa") => new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Seguranca:SENHA_ADMIN_HASH"] = SessaoAdmin.GerarHash(senha, 10_000),
            ["Seguranca:SESSAO_ADMIN_SEGREDO"] = "segredo-de-teste-com-mais-de-32-caracteres",
        }).Build());

    [Fact]
    public void HashGeradoNaoTemCifraoNemCerquilha()
    {
        var hash = SessaoAdmin.GerarHash("senha-de-teste-longa", 10_000);
        Assert.DoesNotContain("$", hash);
        Assert.DoesNotContain("#", hash);
        Assert.StartsWith("pbkdf2-sha256.", hash);
    }

    [Fact]
    public void SenhaConfereSoACerta()
    {
        var sessao = Criar();
        Assert.True(sessao.Configurado);
        Assert.True(sessao.SenhaConfere("senha-de-teste-longa"));
        Assert.False(sessao.SenhaConfere("senha-errada"));
        Assert.False(sessao.SenhaConfere(null));
    }

    [Fact]
    public void TokenValidoAteExpirarEAdulteradoNaoPassa()
    {
        var sessao = Criar();
        var agora = DateTimeOffset.Parse("2026-12-20T12:00:00Z");
        var token = sessao.EmitirToken(agora);
        Assert.True(sessao.TokenValido(token, agora.AddHours(1)));
        Assert.False(sessao.TokenValido(token, agora.AddHours(13)));
        Assert.False(sessao.TokenValido(token + "x", agora));
        Assert.False(sessao.TokenValido(null, agora));
    }

    [Fact]
    public void TrocarSenhaInvalidaSessaoAberta()
    {
        var agora = DateTimeOffset.Parse("2026-12-20T12:00:00Z");
        var token = Criar().EmitirToken(agora);
        Assert.False(Criar("outra-senha-longa").TokenValido(token, agora));
    }

    [Fact]
    public void SemConfiguracaoNaoConfiguraNemAceita()
    {
        var sessao = new SessaoAdmin(new ConfigurationBuilder().Build());
        Assert.False(sessao.Configurado);
        Assert.False(sessao.SenhaConfere("qualquer"));
        Assert.False(sessao.TokenValido("v1.9999999999.x.y", DateTimeOffset.UtcNow));
    }
}
