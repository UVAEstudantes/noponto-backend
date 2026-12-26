using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NoPonto.Application.Conta;
using NoPonto.Application.DTOs.Conta;
using NoPonto.Domain.Entities;
using Xunit;

namespace NoPonto.Tests;

// Avaliacoes de linha e parada: validacao, etiquetas fechadas e
// personalizadas, anti-spam do comentario, resumo escondido com
// pouca gente e modelo.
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
    public void EtiquetasPersonalizadasValidasNormalizamEDeduplicam()
    {
        // Fechada volta no codigo canonico; personalizada preserva a
        // grafia, colapsa espacos e aceita acento e hifen.
        Assert.Empty(AvaliacoesConta.Validar(
            Pedido(etiquetas:
                ["PONTUAL", "  Ônibus   cheio ", "ar-condicionado"]),
            out var validada));
        Assert.Equal(
            ["pontual", "Ônibus cheio", "ar-condicionado"],
            validada!.Etiquetas);
        // Repetida so mudando a caixa conta uma vez, inclusive
        // fechada contra personalizada com o mesmo texto.
        Assert.Empty(AvaliacoesConta.Validar(
            Pedido(etiquetas: ["Lotado", "LOTADO", "pontual", "Pontual"]),
            out var deduplicada));
        Assert.Equal(["Lotado", "pontual"], deduplicada!.Etiquetas);
        // Palavra fora da lista fechada do alvo e personalizada.
        Assert.Empty(AvaliacoesConta.Validar(
            Pedido(etiquetas: ["coberta", "inventada"]), out _));
    }

    [Fact]
    public void EtiquetaPersonalizadaInvalidaOuDemaisRecusa()
    {
        foreach (var etiqueta in new[]
        {
            "tres palavras aqui",          // mais de 2 palavras
            new string('a', 25),          // mais de 24 caracteres
            "<b>lotada</b>",              // HTML
            "www.exemplo.com",            // link
            "https://exemplo.com",        // link
            "muito_lotado",               // sublinhado fora da fechada
            "-lotada", "lotada-", "muito--lotado",
            "lotada!", "ônibus 🚌",
        })
            Assert.NotEmpty(AvaliacoesConta.Validar(
                Pedido(etiquetas: [etiqueta]), out _));
        // Fechada e personalizada somam no teto de 3.
        Assert.NotEmpty(AvaliacoesConta.Validar(
            Pedido(etiquetas:
                ["pontual", "lotada", "segura", "bem cheia"]),
            out _));
        Assert.NotEmpty(AvaliacoesConta.Validar(
            Pedido(etiquetas:
                ["pontual", "lotada", "segura", "confortavel"]),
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
    public void ResumoAgrupaPersonalizadaSemDiferenciarCaixa()
    {
        var avaliacoes = new List<(int, IReadOnlyList<string>)>
        {
            (5, ["Bem cheia"]),
            (4, ["bem cheia"]),
            (4, ["BEM CHEIA"]),
            (3, ["pontual"]),
            (5, []),
        };
        var (_, _, etiquetas) = AvaliacoesConta.CalcularResumo(avaliacoes);
        Assert.Equal(2, etiquetas!.Count);
        Assert.Equal(3, etiquetas[0].Total);
        Assert.Equal("bem cheia", etiquetas[0].Codigo.ToLowerInvariant());
    }

    [Fact]
    public void MesAnoUsaHorarioDoRioSemDataExata()
    {
        Assert.Equal("2025-12", AvaliacoesConta.MesAno(
            new DateTimeOffset(2026, 1, 1, 2, 0, 0, TimeSpan.Zero)));
        Assert.Equal("2026-01", AvaliacoesConta.MesAno(
            new DateTimeOffset(2026, 1, 1, 3, 0, 0, TimeSpan.Zero)));
    }

    // O mes/ano da lista publica vem da avaliacao (criada e
    // atualizada ao editar), nunca da data de cadastro da conta:
    // conta antiga avaliando agora mostra o mes de agora.
    [Fact]
    public void MesAnoDaAvaliacaoNaoVemDaConta()
    {
        var conta = new ContaUsuario
        {
            CriadoEm = new DateTimeOffset(
                2024, 3, 10, 12, 0, 0, TimeSpan.Zero),
        };
        var avaliacao = new ContaAvaliacao
        {
            CriadoEm = new DateTimeOffset(
                2026, 11, 5, 12, 0, 0, TimeSpan.Zero),
            AtualizadoEm = new DateTimeOffset(
                2026, 12, 20, 12, 0, 0, TimeSpan.Zero),
        };
        Assert.Equal("2024-03",
            AvaliacoesConta.MesAno(conta.CriadoEm));
        Assert.Equal("2026-12",
            AvaliacoesConta.MesAno(avaliacao.AtualizadoEm));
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
            "aviao", "x", 1, 20, null, null, CancellationToken.None);
        Assert.NotNull(resultado.Erros);
        Assert.Null(resultado.Resumo);
    }

    [Theory]
    [InlineData(null, "recentes")]
    [InlineData("", "recentes")]
    [InlineData("recentes", "recentes")]
    [InlineData("antigas", "antigas")]
    [InlineData("nota_maior", "nota_maior")]
    [InlineData(" NOTA_MENOR ", "nota_menor")]
    [InlineData("maior_nota", null)]
    [InlineData("-nota", null)]
    public void OrdenacaoDaListaDeComentarios(
        string? ordenacao, string? esperada) =>
        Assert.Equal(esperada,
            AvaliacoesConta.NormalizarOrdenacao(ordenacao));

    // So nota e nota com etiqueta, sem comentario, aparecem na lista
    // do alvo e contam no total; ordenacao e filtro valem para elas.
    [Fact]
    public void ListaDoAlvoIncluiSemComentarioOrdenaEFiltra()
    {
        var dia = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
        var linhas = new[]
        {
            new { Nota = 5, Data = dia, Id = Guid.NewGuid(),
                Comentario = (string?)null, Etiquetas = Array.Empty<string>() },
            new { Nota = 5, Data = dia.AddHours(1), Id = Guid.NewGuid(),
                Comentario = (string?)null, Etiquetas = new[] { "Bem cheia" } },
            new { Nota = 2, Data = dia.AddHours(2), Id = Guid.NewGuid(),
                Comentario = (string?)"Demorou muito.",
                Etiquetas = new[] { "atrasa_muito" } },
            new { Nota = 5, Data = dia.AddHours(1), Id = Guid.NewGuid(),
                Comentario = (string?)"Passou no horario.",
                Etiquetas = Array.Empty<string>() },
        }.AsQueryable();

        var recentes = AvaliacoesConta.FiltrarEOrdenarListadas(
            linhas, "recentes", null,
            x => x.Nota, x => x.Data, x => x.Id).ToList();
        Assert.Equal(4, recentes.Count);
        Assert.Equal(2, recentes.Count(x => x.Comentario is null));
        Assert.Equal(2, recentes[0].Nota);

        var notaCinco = AvaliacoesConta.FiltrarEOrdenarListadas(
            linhas, "antigas", 5,
            x => x.Nota, x => x.Data, x => x.Id).ToList();
        Assert.Equal(3, notaCinco.Count);
        Assert.Null(notaCinco[0].Comentario);
        Assert.Empty(notaCinco[0].Etiquetas);

        var maior = AvaliacoesConta.FiltrarEOrdenarListadas(
            linhas, "nota_maior", null,
            x => x.Nota, x => x.Data, x => x.Id).ToList();
        Assert.Equal([5, 5, 5, 2], maior.Select(x => x.Nota).ToArray());
        var menor = AvaliacoesConta.FiltrarEOrdenarListadas(
            linhas, "nota_menor", null,
            x => x.Nota, x => x.Data, x => x.Id).ToList();
        Assert.Equal([2, 5, 5, 5], menor.Select(x => x.Nota).ToArray());
    }

    [Theory]
    [InlineData(1, 10, 1, 10, 0L)]
    [InlineData(3, 10, 3, 10, 20L)]
    [InlineData(0, 10, 1, 10, 0L)]
    [InlineData(-5, 0, 1, 1, 0L)]
    [InlineData(2, -1, 2, 1, 1L)]
    [InlineData(1, 51, 1, 50, 0L)]
    [InlineData(2, 999, 2, 50, 50L)]
    public void PaginacaoAjustaPaginaETamanhoParaAFaixa(
        int pagina, int tamanho, int paginaEsperada,
        int tamanhoEsperado, long pularEsperado)
    {
        var (paginaEfetiva, tamanhoEfetivo, pular) =
            AvaliacoesConta.NormalizarPaginacao(pagina, tamanho);
        Assert.Equal(paginaEsperada, paginaEfetiva);
        Assert.Equal(tamanhoEsperado, tamanhoEfetivo);
        Assert.Equal(pularEsperado, pular);
        Assert.Equal(10, AvaliacoesConta.TamanhoPadraoPagina);
        Assert.Equal(50, AvaliacoesConta.TamanhoMaximoPagina);
    }

    [Fact]
    public void PaginacaoComPaginaEnormeNaoEstoura()
    {
        var (pagina, tamanho, pular) = AvaliacoesConta
            .NormalizarPaginacao(int.MaxValue, 50);
        Assert.Equal(int.MaxValue, pagina);
        Assert.Equal(50, tamanho);
        Assert.Equal((long)(int.MaxValue - 1) * 50, pular);
        Assert.False(AvaliacoesConta.TemMais(pagina, tamanho, 25));
    }

    [Theory]
    [InlineData(1, 10, 25, true)]
    [InlineData(2, 10, 25, true)]
    [InlineData(3, 10, 25, false)]
    [InlineData(2, 10, 20, false)]
    [InlineData(1, 10, 10, false)]
    [InlineData(1, 10, 0, false)]
    [InlineData(4, 10, 25, false)]
    public void TemMaisUsaTotalFiltrado(
        int pagina, int tamanho, int total, bool esperado) =>
        Assert.Equal(esperado,
            AvaliacoesConta.TemMais(pagina, tamanho, total));

    // Paginar a lista ordenada e filtrada nao repete nem pula item,
    // mesmo com nota e data empatadas: o desempate por id segura a
    // ordem entre uma pagina e outra.
    [Fact]
    public void PaginasDaListaOrdenadaEFiltradaNaoRepetemNemPulam()
    {
        var dia = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
        var linhas = Enumerable.Range(0, 7).Select(i => new
        {
            Nota = i == 6 ? 2 : 5,
            Data = dia,
            Id = Guid.Parse(
                $"00000000-0000-0000-0000-{i + 1:D12}"),
        }).AsQueryable();

        foreach (var ordem in new[]
        {
            "recentes", "antigas", "nota_maior", "nota_menor",
        })
        {
            var ordenadas = AvaliacoesConta.FiltrarEOrdenarListadas(
                linhas, ordem, 5,
                x => x.Nota, x => x.Data, x => x.Id).ToList();
            Assert.Equal(6, ordenadas.Count);

            var paginas = Enumerable.Range(1, 3).Select(pagina =>
            {
                var (_, tamanho, pular) = AvaliacoesConta
                    .NormalizarPaginacao(pagina, 2);
                Assert.Equal(
                    pagina < 3,
                    AvaliacoesConta.TemMais(
                        pagina, tamanho, ordenadas.Count));
                return ordenadas.Skip((int)pular).Take(tamanho).ToList();
            }).ToList();

            var juntas = paginas.SelectMany(p => p).ToList();
            Assert.Equal(
                ordenadas.Select(x => x.Id).ToArray(),
                juntas.Select(x => x.Id).ToArray());
            Assert.Equal(6, juntas.Select(x => x.Id).Distinct().Count());
        }
    }

    // Contrato da lista publica: campos novos de paginacao convivem
    // com os de sempre, nos nomes que o app le.
    [Fact]
    public void ResumoSerializaTotalPaginaTamanhoETemMais()
    {
        var resumo = new ResumoAvaliacoesDto(
            "linha", "linha-838", 25, 4.2,
            new Dictionary<string, int> { ["5"] = 10 },
            [new EtiquetaResumoDto("pontual", 3)],
            [new ComentarioAvaliacaoDto(
                Guid.NewGuid(), "Nome", "iniciais", "#f2b705", null,
                5, ["pontual"], null, "2026-12")],
            Pagina: 2, Tamanho: 10, TotalComentarios: 25,
            Total: 25, TemMais: true);
        var json = JsonSerializer.Serialize(resumo, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        });
        foreach (var campo in new[]
        {
            "\"totalAvaliacoes\":25", "\"media\":4.2",
            "\"distribuicao\":", "\"comentarios\":",
            "\"pagina\":2", "\"tamanho\":10",
            "\"totalComentarios\":25", "\"total\":25",
            "\"temMais\":true", "\"avatarTipo\":\"iniciais\"",
            "\"avatarCor\":\"#f2b705\"",
        })
            Assert.Contains(campo, json);
    }

    // Busca da moderacao alcanca as etiquetas: a subconsulta precisa
    // converter o jsonb para texto, senao o PostgreSQL recusa o
    // ILIKE. Banco nao aberto, so a traducao da consulta.
    [Fact]
    public void BuscaAdminPorEtiquetaConverteJsonbParaTexto()
    {
        using var db = new TransporteDbContext(
            new DbContextOptionsBuilder<TransporteDbContext>()
                .UseNpgsql("Host=localhost;Database=not-opened",
                    x => x.UseNetTopologySuite())
                .Options);
        var sql = AvaliacoesConta
            .ComEtiquetaBusca(db, "%bem cheia%")
            .Where(a => a.ApagadoEm == null)
            .ToQueryString();
        Assert.Contains("\"Etiquetas\"::text ILIKE", sql);
    }

    [Fact]
    public async Task ResumoComOrdenacaoOuNotaInvalidaRecusaAntesDoBanco()
    {
        var servico = ServicoSemBanco();
        foreach (var (ordenacao, nota) in new (string?, int?)[]
        {
            ("maior_nota", null), (null, 0), (null, 6),
        })
        {
            var resultado = await servico.ResumoAsync(
                "linha", "linha-838", 1, 20, ordenacao, nota,
                CancellationToken.None);
            Assert.NotNull(resultado.Erros);
            Assert.Null(resultado.Resumo);
        }
    }
}
