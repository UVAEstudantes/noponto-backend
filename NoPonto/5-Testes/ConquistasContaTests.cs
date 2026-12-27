using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using NoPonto.Application.Conta;
using NoPonto.Application.DTOs.Conta;
using NoPonto.Domain.Entities;
using Xunit;

namespace NoPonto.Tests;

// Conquistas da conta: catalogo fechado com XP, nivel calculado,
// sincronizacao por uniao validada, raridade com amostra minima e
// contrato publico sem login nem id. Fluxo com banco fica para
// integracao com PostgreSQL descartavel, como o resto da conta.
public sealed class ConquistasContaTests
{
    private static TransporteDbContext BancoSemAbrir() =>
        new(new DbContextOptionsBuilder<TransporteDbContext>()
            .UseNpgsql("Host=localhost;Database=not-opened",
                x => x.UseNetTopologySuite())
            .Options);

    // Catalogo espelha o do app, feriados anuais incluidos, e o
    // XP sai dele: id inventado nao soma nada.
    [Fact]
    public void CatalogoTemXpFechadoEFeriadosAnuais()
    {
        Assert.Equal(87, ContaService.CatalogoConquistas.Count);
        Assert.Equal(10,
            ContaService.CatalogoConquistas["primeiro-embarque"]);
        Assert.Equal(150,
            ContaService.CatalogoConquistas["feriado-natal-2026"]);
        Assert.Equal(120,
            ContaService.CatalogoConquistas["feriado-sao-joao-2035"]);
        Assert.Equal(70, ContaService.XpDasConquistas(
            ["primeiro-embarque", "de-busao", "primeiro-embarque"]));
        Assert.Equal(0, ContaService.XpDasConquistas(["inventada"]));
    }

    // Mesma escada de niveis que o app mostrava localmente.
    [Theory]
    [InlineData(0, 1, "Turista", 100)]
    [InlineData(99, 1, "Turista", 100)]
    [InlineData(100, 2, "Passageiro", 250)]
    [InlineData(899, 4, "Veterano do ponto", 900)]
    [InlineData(3000, 8, "NoPonto honorário", null)]
    [InlineData(9999, 8, "NoPonto honorário", null)]
    public void NivelCalculadoDoXp(
        int xp, int nivel, string titulo, int? xpProximo)
    {
        var calculado = ContaService.NivelDoXp(xp);
        Assert.Equal(nivel, calculado.Nivel);
        Assert.Equal(titulo, calculado.Titulo);
        Assert.Equal(xpProximo, calculado.XpProximoNivel);
    }

    // Abaixo da amostra minima nao sai percentual nenhum; acima,
    // percentual das contas ativas e faixa pela escada fechada.
    [Fact]
    public void RaridadeAindaMedindoAteAmostraMinima()
    {
        var medindo = ContaService.CalcularRaridade(
            5, ContaService.AmostraMinimaRaridade - 1);
        Assert.Equal("ainda_medindo", medindo.Status);
        Assert.Null(medindo.Percentual);
        Assert.Null(medindo.Faixa);

        Assert.Equal("comum",
            ContaService.CalcularRaridade(50, 100).Faixa);
        Assert.Equal("incomum",
            ContaService.CalcularRaridade(25, 100).Faixa);
        Assert.Equal("raro",
            ContaService.CalcularRaridade(10, 100).Faixa);
        Assert.Equal("epico",
            ContaService.CalcularRaridade(3, 100).Faixa);
        var lendario = ContaService.CalcularRaridade(1, 100);
        Assert.Equal("lendario", lendario.Faixa);
        Assert.Equal(1.0, lendario.Percentual);
        Assert.Equal("medida", lendario.Status);
    }

    // Sincronizacao: id desconhecido vai para ignoradas sem
    // derrubar o resto, duplicado entra uma vez, destaque acima
    // de 3 e banner/cor fora do catalogo sao erro. Nulo mantem o
    // guardado (destaque/banner/cor), lista vazia limpa destaque.
    [Fact]
    public void SincronizacaoValidaEIgnoraDesconhecido()
    {
        Assert.Empty(ContaService.ValidarSincronizacaoConquistas(
            new SincronizarConquistasRequest(
                ["de-busao", "de-busao", "trofeu-do-futuro"],
                ["de-busao"], "ceu", "azul"),
            out var validada));
        Assert.Equal(["de-busao"], validada!.Conquistados);
        Assert.Equal(["trofeu-do-futuro"], validada.Ignoradas);
        Assert.Equal("ceu", validada.Banner);
        Assert.Equal("azul", validada.CorBanner);

        Assert.Empty(ContaService.ValidarSincronizacaoConquistas(
            new SincronizarConquistasRequest(null, []), out var vazia));
        Assert.Empty(vazia!.Conquistados);
        Assert.Empty(vazia.Destaque!);
        Assert.Null(vazia.Banner);

        foreach (var pedido in new[]
        {
            new SincronizarConquistasRequest(
                [], ["de-busao", "nos-trilhos", "vigilante",
                     "primeiro-embarque"]),
            new SincronizarConquistasRequest([], null, "praia"),
            new SincronizarConquistasRequest([], null, null, "preto"),
        })
            Assert.NotEmpty(
                ContaService.ValidarSincronizacaoConquistas(
                    pedido, out _));
    }

    // Banner/cor tambem pelo PUT do perfil publico, com nulo
    // mantendo o guardado, e conta nova nasce no padrao do app.
    [Fact]
    public void BannerPadraoEValidacaoNoPerfil()
    {
        var conta = new ContaUsuario();
        Assert.Equal("baia", conta.BannerPerfil);
        Assert.Equal("dourado", conta.CorBannerPerfil);

        Assert.Empty(ContaService.ValidarPerfilPublico(
            new SalvarPerfilPublicoRequest(
                false, null, null, null, null, null,
                Banner: "farol", CorBanner: "coral"),
            "meu_login", out var validado));
        Assert.Equal("farol", validado!.Banner);
        Assert.Equal("coral", validado.CorBanner);

        Assert.Empty(ContaService.ValidarPerfilPublico(
            new SalvarPerfilPublicoRequest(
                false, null, null, null, null, null),
            "meu_login", out var semBanner));
        Assert.Null(semBanner!.Banner);
        Assert.Null(semBanner.CorBanner);

        Assert.NotEmpty(ContaService.ValidarPerfilPublico(
            new SalvarPerfilPublicoRequest(
                false, null, null, null, null, null,
                Banner: "praia"),
            "meu_login", out _));
    }

    // Apagar/anonimizar volta banner e cor ao padrao, junto com o
    // resto do perfil.
    [Fact]
    public void AnonimizarResetaBannerECor()
    {
        var conta = new ContaUsuario
        {
            BannerPerfil = "farol",
            CorBannerPerfil = "roxo",
            PerfilPublico = true,
        };
        ContaService.AnonimizarConta(
            conta, DateTimeOffset.UtcNow);
        Assert.Equal("baia", conta.BannerPerfil);
        Assert.Equal("dourado", conta.CorBannerPerfil);
        Assert.False(conta.PerfilPublico);
    }

    // Contrato publico sem login, id de conta nem data exata: se
    // um campo desses entrar nos DTOs publicos, este teste quebra.
    [Fact]
    public void DtosPublicosNaoExpoemLoginNemId()
    {
        foreach (var tipo in new[]
        {
            typeof(PerfilPublicoDto), typeof(ConquistasPublicasDto),
            typeof(ConquistaPublicaDto),
            typeof(RaridadesConquistasDto), typeof(RaridadeItemDto),
        })
        {
            var propriedades = tipo.GetProperties()
                .Select(p => p.Name.ToLowerInvariant()).ToList();
            Assert.DoesNotContain(propriedades,
                nome => nome.Contains("login") ||
                        nome.Contains("nick") ||
                        nome.Contains("contaid") ||
                        nome.Contains("email") ||
                        nome.Contains("senha"));
        }
    }

    // Modelo: uma linha por conta e conquista, destaque so 0..2,
    // banner/cor com padrao e checks fechados.
    [Fact]
    public void ModeloConquistasTemUnicidadeEDestaqueLimitado()
    {
        using var db = BancoSemAbrir();
        // Checks so existem no modelo de design-time; o modelo de
        // runtime otimizado recusa GetCheckConstraints.
        var modelo = db.GetService<IDesignTimeModel>().Model;
        var conquista = modelo.FindEntityType(typeof(ContaConquista))!;
        Assert.Equal("ContasConquistas", conquista.GetTableName());
        Assert.Contains(conquista.GetIndexes(), indice =>
            indice.IsUnique &&
            indice.Properties.Select(p => p.Name)
                .SequenceEqual(["ContaId", "ConquistaId"]));
        Assert.Contains(conquista.GetCheckConstraints(), check =>
            check.Name == "CK_ContasConquistas_DestaqueOrdem");

        var conta = modelo.FindEntityType(typeof(ContaUsuario))!;
        Assert.Equal("baia", conta.FindProperty(
            nameof(ContaUsuario.BannerPerfil))!.GetDefaultValue());
        Assert.Equal("dourado", conta.FindProperty(
            nameof(ContaUsuario.CorBannerPerfil))!.GetDefaultValue());
        Assert.Contains(conta.GetCheckConstraints(), check =>
            check.Name == "CK_ContasUsuarios_BannerPerfil");
        Assert.Contains(conta.GetCheckConstraints(), check =>
            check.Name == "CK_ContasUsuarios_CorBannerPerfil");
    }
}
