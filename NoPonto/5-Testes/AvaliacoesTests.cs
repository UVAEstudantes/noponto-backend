using Microsoft.EntityFrameworkCore;
using NoPonto.Application.Conta;
using NoPonto.Application.DTOs.Conta;
using NoPonto.Domain.Entities;
using Xunit;

namespace NoPonto.Tests;

// Avaliacoes de linha e parada: validacao, etiquetas fechadas,
// anti-spam do comentario, resumo escondido com pouca gente e modelo.
// Fluxo completo com banco fica para integracao com PostgreSQL
// descartavel, como o resto da conta.
public sealed class AvaliacoesTests
{
    private static SalvarAvaliacaoRequest Pedido(
        string tipo = "linha", int nota = 4,
        IReadOnlyList<string>? etiquetas = null,
        string? comentario = "Passa no horario quase sempre.") => new(
        tipo, "linha-838", "onibus", nota,
        etiquetas ?? ["pontual"], comentario);

    [Fact]
    public void ValidacaoAceitaLinhaEParada()
    {
        Assert.Empty(AvaliacoesConta.Validar(Pedido(), out var linha));
        Assert.Equal("linha", linha!.TipoAlvo);
        Assert.Empty(AvaliacoesConta.Validar(
            Pedido("parada", etiquetas: ["coberta", "iluminada"]),
            out var parada));
        Assert.Equal(["coberta", "iluminada"], parada!.Etiquetas);
        // Etiqueta repetida conta uma vez; comentario vazio vira nulo.
        Assert.Empty(AvaliacoesConta.Validar(
            Pedido(etiquetas: ["pontual", "pontual"], comentario: "  "),
            out var semComentario));
        Assert.Single(semComentario!.Etiquetas);
        Assert.Null(semComentario.Comentario);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void NotaForaDaFaixaRecusa(int nota) =>
        Assert.NotEmpty(AvaliacoesConta.Validar(Pedido(nota: nota), out _));

    [Fact]
    public void EtiquetaDeOutroAlvoOuDemaisRecusa()
    {
        // Coberta e etiqueta de parada, nao de linha.
        Assert.NotEmpty(AvaliacoesConta.Validar(
            Pedido(etiquetas: ["coberta"]), out _));
        Assert.NotEmpty(AvaliacoesConta.Validar(
            Pedido(etiquetas: ["inventada"]), out _));
        Assert.NotEmpty(AvaliacoesConta.Validar(
            Pedido(etiquetas: ["pontual", "lotada", "segura", "confortavel"]),
            out _));
    }

    [Fact]
    public void ComentarioLongoHtmlLinkERepeticaoRecusam()
    {
        Assert.NotEmpty(AvaliacoesConta.Validar(
            Pedido(comentario: new string('a', 281)), out _));
        Assert.NotEmpty(AvaliacoesConta.Validar(
            Pedido(comentario: "<b>muito</b> lotada"), out _));
        Assert.NotEmpty(AvaliacoesConta.Validar(
            Pedido(comentario: "veja https://exemplo.com e www.outro.com"),
            out _));
        Assert.NotEmpty(AvaliacoesConta.Validar(
            Pedido(comentario: "lotadaaaaaaaaaaaaaaaaaaaaaa demais"), out _));
        // Um link so e texto com sinal de menor passam.
        Assert.Empty(AvaliacoesConta.Validar(
            Pedido(comentario: "espera < 5 min, veja https://exemplo.com"),
            out _));
    }

    [Fact]
    public void AlvoEModalInvalidosRecusam()
    {
        Assert.NotEmpty(AvaliacoesConta.Validar(
            Pedido(tipo: "aviao"), out _));
        Assert.NotEmpty(AvaliacoesConta.Validar(
            Pedido() with { AlvoId = " " }, out _));
        Assert.NotEmpty(AvaliacoesConta.Validar(
            Pedido() with { Modal = "aviao" }, out _));
        Assert.NotEmpty(AvaliacoesConta.ValidarAlvo(
            "linha", null, out _, out _));
    }

    [Fact]
    public void ResumoEscondeAgregadoComMenosDeCinco()
    {
        var quatro = Enumerable.Range(0, 4)
            .Select(_ => (5, (IReadOnlyList<string>)["pontual"]))
            .ToList();
        var (media, distribuicao, etiquetas) =
            AvaliacoesConta.CalcularResumo(quatro);
        Assert.Null(media);
        Assert.Null(distribuicao);
        Assert.Null(etiquetas);
    }

    [Fact]
    public void ResumoComCincoMostraMediaDistribuicaoEEtiquetas()
    {
        var avaliacoes = new List<(int, IReadOnlyList<string>)>
        {
            (5, ["pontual", "segura"]),
            (4, ["pontual"]),
            (4, ["lotada"]),
            (3, []),
            (5, ["pontual"]),
        };
        var (media, distribuicao, etiquetas) =
            AvaliacoesConta.CalcularResumo(avaliacoes);
        Assert.Equal(4.2, media);
        Assert.Equal(2, distribuicao!["5"]);
        Assert.Equal(0, distribuicao["1"]);
        Assert.Equal("pontual", etiquetas![0].Codigo);
        Assert.Equal(3, etiquetas[0].Total);
    }

    [Fact]
    public void MesAnoUsaHorarioDoRioSemDataExata()
    {
        Assert.Equal("2025-12", AvaliacoesConta.MesAno(
            new DateTimeOffset(2026, 1, 1, 2, 0, 0, TimeSpan.Zero)));
        Assert.Equal("2026-01", AvaliacoesConta.MesAno(
            new DateTimeOffset(2026, 1, 1, 3, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void ModeloTemComentarioOcultaBloqueioEIndicePorAlvo()
    {
        using var db = new TransporteDbContext(
            new DbContextOptionsBuilder<TransporteDbContext>()
                .UseNpgsql("Host=localhost;Database=not-opened",
                    x => x.UseNetTopologySuite())
                .Options);
        var avaliacao = db.Model.FindEntityType(typeof(ContaAvaliacao))!;
        Assert.Equal(280, avaliacao.FindProperty("Comentario")!
            .GetMaxLength());
        Assert.NotNull(avaliacao.FindProperty("OcultaEm"));
        var indice = avaliacao.GetIndexes().Single(i => i.IsUnique);
        Assert.Equal(
            ["ContaId", "TipoAlvo", "AlvoId"],
            indice.Properties.Select(p => p.Name).ToArray());
        var conta = db.Model.FindEntityType(typeof(ContaUsuario))!;
        Assert.NotNull(conta.FindProperty("AvaliacoesBloqueadasEm"));
    }

    // Banco nao aberto de proposito: sem sessao e com alvo invalido a
    // recusa vem antes de qualquer consulta.
    private static AvaliacoesConta ServicoSemBanco()
    {
        var db = new TransporteDbContext(
            new DbContextOptionsBuilder<TransporteDbContext>()
                .UseNpgsql("Host=localhost;Database=not-opened",
                    x => x.UseNetTopologySuite())
                .Options);
        var limite = new LimiteConta();
        var contas = new ContaService(db, new SenhaConta(), limite);
        return new AvaliacoesConta(db, contas, limite);
    }

    [Fact]
    public async Task SalvarSemSessaoRecusaAntesDoBanco()
    {
        var resultado = await ServicoSemBanco().SalvarAsync(
            null, Pedido(), CancellationToken.None);
        Assert.Equal("sessao_invalida", resultado.Erro);
    }

    [Fact]
    public async Task ResumoComAlvoInvalidoRecusaAntesDoBanco()
    {
        var resultado = await ServicoSemBanco().ResumoAsync(
            "aviao", "x", 1, 20, CancellationToken.None);
        Assert.NotNull(resultado.Erros);
        Assert.Null(resultado.Resumo);
    }
}
