using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NoPonto.API.Controllers;
using NoPonto.API.Seguranca;
using Xunit;

namespace NoPonto.Tests;

public sealed class LimiteLoginAdminTests
{
    private static readonly DateTimeOffset Inicio =
        DateTimeOffset.Parse("2026-12-20T12:00:00Z");
    private const string Ip = "203.0.113.10";
    private const string OutroIp = "203.0.113.11";

    private static LimiteLoginAdmin Criar() =>
        new(new ConfigurationBuilder().Build());

    private static void Falhar(LimiteLoginAdmin limite, string ip,
        DateTimeOffset agora, int vezes)
    {
        for (var i = 0; i < vezes; i++)
            limite.RegistrarFalha(ip, agora.AddSeconds(i));
    }

    [Fact]
    public void QuintaFalhaNaJanelaBloqueiaPorQuinzeMinutos()
    {
        var limite = Criar();
        Falhar(limite, Ip, Inicio, 4);
        Assert.False(limite.Bloqueado(Ip, Inicio, out _));

        var bloqueio = limite.RegistrarFalha(Ip, Inicio.AddMinutes(1));
        Assert.Equal(TimeSpan.FromMinutes(15), bloqueio);
        Assert.True(limite.Bloqueado(Ip, Inicio.AddMinutes(1), out var espera));
        Assert.Equal(TimeSpan.FromMinutes(15), espera);
    }

    [Fact]
    public void BloqueioExpiraEVoltaAContarDoZero()
    {
        var limite = Criar();
        Falhar(limite, Ip, Inicio, 5);

        var depois = Inicio.AddMinutes(16);
        Assert.False(limite.Bloqueado(Ip, depois, out _));
        // Falhas de antes do bloqueio nao contam: precisa de cinco novas.
        Falhar(limite, Ip, depois, 4);
        Assert.False(limite.Bloqueado(Ip, depois, out _));
    }

    [Fact]
    public void FalhasForaDaJanelaNaoSomam()
    {
        var limite = Criar();
        Falhar(limite, Ip, Inicio, 4);
        // Quinta falha 16 minutos depois: as quatro primeiras ja sairam
        // da janela de 15, entao nao bloqueia.
        Assert.Null(limite.RegistrarFalha(Ip, Inicio.AddMinutes(16)));
        Assert.False(limite.Bloqueado(Ip, Inicio.AddMinutes(16), out _));
    }

    [Fact]
    public void SucessoLimpaContadorEEscala()
    {
        var limite = Criar();
        Falhar(limite, Ip, Inicio, 4);
        limite.RegistrarSucesso(Ip);
        Falhar(limite, Ip, Inicio.AddMinutes(1), 4);
        Assert.False(limite.Bloqueado(Ip, Inicio.AddMinutes(1), out _));

        // Bloqueou uma vez, entrou certo depois: proximo bloqueio volta
        // aos 15 minutos, sem herdar a escala.
        Falhar(limite, Ip, Inicio.AddMinutes(2), 1);
        Assert.True(limite.Bloqueado(Ip, Inicio.AddMinutes(2), out _));
        limite.RegistrarSucesso(Ip);
        Falhar(limite, Ip, Inicio.AddMinutes(3), 5);
        Assert.True(limite.Bloqueado(Ip, Inicio.AddMinutes(3).AddSeconds(4), out var espera));
        Assert.Equal(TimeSpan.FromMinutes(15), espera);
    }

    [Fact]
    public void IpsSaoIndependentes()
    {
        var limite = Criar();
        Falhar(limite, Ip, Inicio, 5);
        Assert.True(limite.Bloqueado(Ip, Inicio, out _));
        Assert.False(limite.Bloqueado(OutroIp, Inicio, out _));
        Assert.Null(limite.RegistrarFalha(OutroIp, Inicio));
    }

    [Fact]
    public void BloqueiosSeguidosDobramAteOTeto()
    {
        var limite = Criar();
        Falhar(limite, Ip, Inicio, 5);
        Assert.True(limite.Bloqueado(Ip, Inicio.AddSeconds(4), out var primeira));
        Assert.Equal(TimeSpan.FromMinutes(15), primeira);

        var segundo = Inicio.AddMinutes(16);
        Falhar(limite, Ip, segundo, 5);
        Assert.True(limite.Bloqueado(Ip, segundo.AddSeconds(4), out var espera2));
        Assert.Equal(TimeSpan.FromMinutes(30), espera2);

        var terceiro = segundo.AddMinutes(31);
        Falhar(limite, Ip, terceiro, 5);
        Assert.True(limite.Bloqueado(Ip, terceiro.AddSeconds(4), out var espera3));
        Assert.Equal(TimeSpan.FromMinutes(60), espera3);

        var quarto = terceiro.AddMinutes(61);
        Falhar(limite, Ip, quarto, 5);
        Assert.True(limite.Bloqueado(Ip, quarto.AddSeconds(4), out var espera4));
        Assert.Equal(TimeSpan.FromMinutes(60), espera4);
    }

    [Fact]
    public void EscalaZeraDepoisDeUmDiaSemBloqueio()
    {
        var limite = Criar();
        Falhar(limite, Ip, Inicio, 5);
        var bemDepois = Inicio.AddHours(25);
        Falhar(limite, Ip, bemDepois, 5);
        Assert.True(limite.Bloqueado(Ip, bemDepois.AddSeconds(4), out var espera));
        Assert.Equal(TimeSpan.FromMinutes(15), espera);
    }

    // Controller: a quinta senha errada responde 429 com Retry-After, e
    // durante o bloqueio nem a senha certa entra nem a resposta muda.
    [Fact]
    public void LoginBloqueadoResponde429ComRetryAfter()
    {
        var (controller, contexto) = CriarController();
        for (var i = 0; i < 4; i++)
            Assert.Equal(401, Status(controller.Login(new LoginDto("errada"))));

        var quinta = controller.Login(new LoginDto("errada"));
        Assert.Equal(429, Status(quinta));
        var retryAfter = int.Parse(contexto.Response.Headers.RetryAfter.ToString());
        Assert.InRange(retryAfter, 1, 15 * 60);

        var certaDuranteBloqueio = controller.Login(new LoginDto("senha-de-teste-longa"));
        Assert.Equal(429, Status(certaDuranteBloqueio));
    }

    [Fact]
    public void LoginCertoLimpaTentativasDoIp()
    {
        var (controller, _) = CriarController();
        for (var i = 0; i < 4; i++)
            Assert.Equal(401, Status(controller.Login(new LoginDto("errada"))));
        Assert.Equal(200, Status(controller.Login(new LoginDto("senha-de-teste-longa"))));
        for (var i = 0; i < 4; i++)
            Assert.Equal(401, Status(controller.Login(new LoginDto("errada"))));
    }

    private static (AdminLoginController Controller, DefaultHttpContext Contexto)
        CriarController()
    {
        var configuracao = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Seguranca:SENHA_ADMIN_HASH"] =
                    SessaoAdmin.GerarHash("senha-de-teste-longa", 10_000),
                ["Seguranca:SESSAO_ADMIN_SEGREDO"] =
                    "segredo-de-teste-com-mais-de-32-caracteres",
            }).Build();
        var controller = new AdminLoginController(
            new SessaoAdmin(configuracao),
            new LimiteLoginAdmin(configuracao),
            NullLogger<AdminLoginController>.Instance);
        var contexto = new DefaultHttpContext();
        contexto.Connection.RemoteIpAddress = IPAddress.Parse(Ip);
        contexto.Response.Body = new MemoryStream();
        controller.ControllerContext = new ControllerContext { HttpContext = contexto };
        return (controller, contexto);
    }

    private static int Status(ActionResult<SessaoDto> resultado) => resultado.Result switch
    {
        ObjectResult objeto => objeto.StatusCode ?? 200,
        StatusCodeResult codigo => codigo.StatusCode,
        _ => throw new InvalidOperationException(resultado.Result?.GetType().Name),
    };
}
