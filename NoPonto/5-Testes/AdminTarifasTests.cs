using Microsoft.EntityFrameworkCore;
using NoPonto.API.Controllers;
using NoPonto.API.Middlewares;
using NoPonto.Application.DTOs.Tarifas;
using NoPonto.Application.Tarifas;
using NoPonto.Data.Tarifas;
using NoPonto.Domain.Entities;
using Xunit;

namespace NoPonto.Tests;

// Fachada admin de tarifas: montagem da foto agregada, classificacao das
// rotas como administrativas e delegacao da escrita ao TarifaService.
public sealed class AdminTarifasTests
{
    [Fact]
    public void AgregadoSeparaModalCatalogoELinhasComExcecao()
    {
        var onibus = new Modal { Id = Guid.NewGuid(), Nome = "Ônibus" };
        var brt = new Modal { Id = Guid.NewGuid(), Nome = "BRT" };
        var pix = new FormaPagamento { Id = Guid.NewGuid(), Nome = "Pix", NomeNormalizado = "pix",
            Icone = "qr-code", Cor = "#32BCAD" };
        var cartao = new FormaPagamento { Id = Guid.NewGuid(), Nome = "Cartão", NomeNormalizado = "cartão",
            Icone = "credit-card", Cor = null };
        var atualizado = new DateTime(2026, 12, 21, 1, 0, 0, DateTimeKind.Utc);
        var linhaExcecao = new Linha { Id = Guid.NewGuid(), ModalId = onibus.Id, Codigo = "838", Nome = "Campo Grande" };
        var linhaVinculo = new Linha { Id = Guid.NewGuid(), ModalId = onibus.Id, Codigo = "855", Nome = "Magarça" };

        var foto = TarifaService.MontarAdmin(
            [onibus, brt],
            [
                new Tarifa { Id = Guid.NewGuid(), ModalId = onibus.Id, Valor = 4.70m, Fonte = "MANUAL", AtualizadoEmUtc = atualizado },
                new Tarifa { Id = Guid.NewGuid(), LinhaId = linhaExcecao.Id, Valor = 5.00m, Fonte = "ARCGIS_SPPO", AtualizadoEmUtc = atualizado },
            ],
            [pix, cartao],
            [
                new FormaPagamentoVinculo { Id = Guid.NewGuid(), ModalId = onibus.Id, FormaPagamentoId = pix.Id, FormaPagamento = pix },
                new FormaPagamentoVinculo { Id = Guid.NewGuid(), LinhaId = linhaVinculo.Id, FormaPagamentoId = cartao.Id, FormaPagamento = cartao },
                new FormaPagamentoVinculo { Id = Guid.NewGuid(), LinhaId = linhaExcecao.Id, FormaPagamentoId = pix.Id, FormaPagamento = pix },
            ],
            [linhaVinculo, linhaExcecao]);

        // Modais ordenados por nome; BRT sem tarifa vem com tarifa nula.
        Assert.Equal(["BRT", "Ônibus"], foto.Modais.Select(x => x.Nome).ToArray());
        Assert.Null(foto.Modais[0].Tarifa);
        Assert.Empty(foto.Modais[0].FormasPagamento);
        Assert.Equal(new TarifaAdminResposta(4.70m, "MANUAL", atualizado), foto.Modais[1].Tarifa);
        Assert.Equal([pix.Id], foto.Modais[1].FormasPagamento.Select(x => x.Id).ToArray());

        // Catalogo completo, ordenado pelo nome normalizado.
        Assert.Equal([cartao.Id, pix.Id], foto.FormasPagamento.Select(x => x.Id).ToArray());
        Assert.Equal("qr-code", foto.FormasPagamento[1].Icone);
        Assert.Equal("#32BCAD", foto.FormasPagamento[1].Cor);

        // So linhas com excecao ou vinculo proprio, ordenadas por codigo.
        Assert.Equal(["838", "855"], foto.Linhas.Select(x => x.Codigo).ToArray());
        Assert.Equal(new TarifaAdminResposta(5.00m, "ARCGIS_SPPO", atualizado), foto.Linhas[0].Tarifa);
        Assert.Equal(onibus.Id, foto.Linhas[0].ModalId);
        Assert.Equal("Ônibus", foto.Linhas[0].ModalNome);
        Assert.Equal([pix.Id], foto.Linhas[0].FormasPagamento.Select(x => x.Id).ToArray());
        Assert.Null(foto.Linhas[1].Tarifa);
        Assert.Equal([cartao.Id], foto.Linhas[1].FormasPagamento.Select(x => x.Id).ToArray());
    }

    [Theory]
    [InlineData("GET", "/admin/tarifas")]
    [InlineData("PUT", "/admin/tarifas/modais/00000000-0000-0000-0000-000000000000")]
    [InlineData("DELETE", "/admin/tarifas/linhas/00000000-0000-0000-0000-000000000000")]
    [InlineData("POST", "/admin/tarifas/formas-pagamento")]
    [InlineData("PUT", "/admin/tarifas/formas-pagamento/00000000-0000-0000-0000-000000000000")]
    [InlineData("DELETE", "/admin/tarifas/modais/00000000-0000-0000-0000-000000000000/formas-pagamento/00000000-0000-0000-0000-000000000000")]
    [InlineData("GET", "/admin/tarifas/linhas")]
    [InlineData("DELETE", "/admin/tarifas/formas-pagamento/00000000-0000-0000-0000-000000000000")]
    public void RotasDaFachadaExigemChaveAdmin(string metodo, string rota) =>
        Assert.True(RotasAdministrativas.ExigeChaveAdmin(metodo, rota));

    // A escrita da fachada cai na mesma validacao do servico antes de
    // qualquer acesso ao banco: valor invalido e icone fora do catalogo
    // retornam 400 sem abrir conexao.
    [Fact]
    public async Task EscritaInvalidaRecusadaPeloServico()
    {
        var options = new DbContextOptionsBuilder<TransporteDbContext>()
            .UseNpgsql("Host=localhost;Database=not-opened", x => x.UseNetTopologySuite()).Options;
        await using var db = new TransporteDbContext(options);
        var controller = new AdminTarifasController(new TarifaService(db, new TarifasStore(db)));

        var tarifa = await Assert.ThrowsAsync<TarifasException>(() =>
            controller.DefinirModal(Guid.NewGuid(), new TarifaValorRequest { Valor = -1 }, default));
        Assert.Equal(400, tarifa.Status);

        var forma = await Assert.ThrowsAsync<TarifasException>(() =>
            controller.CriarForma(new FormaPagamentoRequest { Nome = "Pix", Icone = "desconhecido" }, default));
        Assert.Equal(400, forma.Status);
    }

    // Busca vazia nao lista a rede inteira nem consulta o banco.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BuscaDeLinhasVaziaRetornaListaVazia(string? busca)
    {
        var options = new DbContextOptionsBuilder<TransporteDbContext>()
            .UseNpgsql("Host=localhost;Database=not-opened", x => x.UseNetTopologySuite()).Options;
        await using var db = new TransporteDbContext(options);
        var controller = new AdminTarifasController(new TarifaService(db, new TarifasStore(db)));
        var resposta = await controller.BuscarLinhas(busca, default);
        var linhas = Assert.IsAssignableFrom<IReadOnlyList<LinhaBuscaAdminResposta>>(
            Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(resposta.Result).Value);
        Assert.Empty(linhas);
    }
}
