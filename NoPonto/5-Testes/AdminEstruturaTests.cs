using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using NoPonto.API.Configuration;
using NoPonto.API.Controllers;
using NoPonto.API.Middlewares;
using NoPonto.Application.AdminEstrutura;
using NoPonto.Application.DTOs.Compartilhado;
using NoPonto.Application.DTOs.EstruturaAdmin;
using NoPonto.Application.Tarifas;
using NoPonto.Data.Tarifas;
using NoPonto.Domain.Entities;
using NoPonto.Domain.Tarifas;
using Xunit;

namespace NoPonto.Tests;

// Area admin de estrutura sem banco: parser de ordenacao, paginacao,
// validacoes de edicao, diff, hash, rotas administrativas e gzip.
public sealed class AdminEstruturaTests
{
    private static TransporteDbContext Db() => new(new DbContextOptionsBuilder<TransporteDbContext>()
        .UseNpgsql("Host=localhost;Database=not-opened", x => x.UseNetTopologySuite()).Options);

    [Fact]
    public void OrdenacaoDeclarativaRespeitaSinalEOrdem()
    {
        var campos = ConsultaAdmin.ParseOrdenacao("-atualizadoEmUtc,codigo",
            ["atualizadoEmUtc", "codigo", "valor"], "codigo");
        Assert.Equal(
            [new CampoOrdenacaoAdmin("atualizadoEmUtc", true),
             new CampoOrdenacaoAdmin("codigo", false)], campos);
        // Sem ordenar vale o padrao do endpoint; caixa nao importa.
        Assert.Equal([new CampoOrdenacaoAdmin("codigo", false)],
            ConsultaAdmin.ParseOrdenacao(null, ["codigo"], "codigo"));
        Assert.Equal([new CampoOrdenacaoAdmin("codigo", true)],
            ConsultaAdmin.ParseOrdenacao(" -CODIGO ", ["codigo"], "codigo"));
    }

    [Theory]
    [InlineData("senha")]
    [InlineData("-")]
    [InlineData("codigo,,nome")]
    [InlineData("codigo,codigo")]
    [InlineData("+codigo")]
    [InlineData("codigo;DROP TABLE Linhas")]
    public void OrdenacaoForaDaAllowlistRecusada(string ordenar) =>
        Assert.Throws<ArgumentException>(() => ConsultaAdmin.ParseOrdenacao(
            ordenar, ["codigo", "nome"], "codigo"));

    [Theory]
    [InlineData(0, 25)]
    [InlineData(-1, 25)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    public void PaginacaoForaDosLimitesRecusada(int page, int pageSize) =>
        Assert.Throws<ArgumentException>(() =>
            ConsultaAdmin.ValidarPaginacao(page, pageSize, 25));

    [Fact]
    public void PaginacaoPadraoETeto()
    {
        Assert.Equal((1, 50), ConsultaAdmin.ValidarPaginacao(null, null, 50));
        Assert.Equal((3, 100), ConsultaAdmin.ValidarPaginacao(3, 100, 50));
        var pagina = ConsultaAdmin.Paginar(new[] { 1, 2 }, 2, 2, 5);
        Assert.Equal(3, pagina.TotalPaginas);
        Assert.Equal(5, pagina.TotalRegistros);
    }

    [Fact]
    public void BuscaSemAcentoEEscapada()
    {
        Assert.Equal("%Magarca%", ConsultaAdmin.PadraoBusca(" Magarça "));
        Assert.Equal("%100\\%%", ConsultaAdmin.PadraoBusca("100%"));
        Assert.Null(ConsultaAdmin.PadraoBusca("   "));
    }

    [Theory]
    [InlineData("GET", "/admin/estrutura/modais")]
    [InlineData("GET", "/admin/estrutura/linhas")]
    [InlineData("GET", "/admin/estrutura/linhas/00000000-0000-0000-0000-000000000000")]
    [InlineData("GET", "/admin/estrutura/padroes/00000000-0000-0000-0000-000000000000")]
    [InlineData("GET", "/admin/estrutura/versoes/00000000-0000-0000-0000-000000000000")]
    [InlineData("GET", "/admin/estrutura/paradas/proximas")]
    [InlineData("PUT", "/admin/estrutura/paradas/00000000-0000-0000-0000-000000000000/localizacao")]
    [InlineData("POST", "/admin/estrutura/padroes/00000000-0000-0000-0000-000000000000/versoes")]
    [InlineData("POST", "/admin/estrutura/padroes/00000000-0000-0000-0000-000000000000/versoes/00000000-0000-0000-0000-000000000000/publicar")]
    [InlineData("POST", "/admin/estrutura/padroes/00000000-0000-0000-0000-000000000000/versoes/00000000-0000-0000-0000-000000000000/ativar-teste")]
    [InlineData("POST", "/admin/estrutura/padroes/00000000-0000-0000-0000-000000000000/teste/confirmar")]
    [InlineData("POST", "/admin/estrutura/padroes/00000000-0000-0000-0000-000000000000/teste/recusar")]
    [InlineData("GET", "/admin/estrutura/auditoria")]
    [InlineData("GET", "/admin/tarifas/excecoes")]
    [InlineData("GET", "/admin/tarifas/icones")]
    public void RotasDeEstruturaExigemChaveAdmin(string metodo, string rota) =>
        Assert.True(RotasAdministrativas.ExigeChaveAdmin(metodo, rota));

    [Fact]
    public void GzipSoNasLeiturasGrandes()
    {
        Assert.True(CompressaoHttpPublica.DeveComprimir("GET", "/admin/estrutura/versoes/x"));
        Assert.True(CompressaoHttpPublica.DeveComprimir("GET", "/paradas"));
        Assert.False(CompressaoHttpPublica.DeveComprimir("POST", "/admin/estrutura/padroes/x/versoes"));
        Assert.False(CompressaoHttpPublica.DeveComprimir("GET", "/admin/tarifas"));
        Assert.False(CompressaoHttpPublica.DeveComprimir("GET", "/radar/sessao"));
    }

    [Fact]
    public void GeometriaValidaArredondaSeteCasas()
    {
        var coordenadas = AdminEstruturaService.ValidarGeometria(new GeometriaGeoJsonAdmin(
            "LineString", [[-43.123456789, -22.9], [-43.2, -22.91]]));
        Assert.Equal(-43.1234568, coordenadas[0].X);
        Assert.Equal(-22.9, coordenadas[0].Y);
    }

    [Theory]
    [InlineData("Point")]
    [InlineData("")]
    public void GeometriaTipoErradoRecusada(string tipo) =>
        Assert.Throws<AdminEstruturaException>(() =>
            AdminEstruturaService.ValidarGeometria(new GeometriaGeoJsonAdmin(tipo,
                [[-43.1, -22.9], [-43.2, -22.9]])));

    [Fact]
    public void GeometriaCurtaOuDuplicadaRecusada()
    {
        Assert.Throws<AdminEstruturaException>(() =>
            AdminEstruturaService.ValidarGeometria(new GeometriaGeoJsonAdmin(
                "LineString", [[-43.1, -22.9]])));
        Assert.Throws<AdminEstruturaException>(() =>
            AdminEstruturaService.ValidarGeometria(new GeometriaGeoJsonAdmin(
                "LineString", [[-43.1, -22.9], [-43.1, -22.9], [-43.2, -22.9]])));
        Assert.Throws<AdminEstruturaException>(() =>
            AdminEstruturaService.ValidarGeometria(new GeometriaGeoJsonAdmin(
                "LineString", [[-43.1, -91], [-43.2, -22.9]])));
    }

    [Fact]
    public void OcorrenciasInvalidasRecusadas()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        AdminEstruturaService.ValidarOcorrencias([a, b, a]);
        Assert.Throws<AdminEstruturaException>(() =>
            AdminEstruturaService.ValidarOcorrencias([a]));
        Assert.Throws<AdminEstruturaException>(() =>
            AdminEstruturaService.ValidarOcorrencias([a, a]));
        Assert.Throws<AdminEstruturaException>(() =>
            AdminEstruturaService.ValidarOcorrencias([a, Guid.Empty]));
    }

    [Fact]
    public void ProjecaoNaoMonotonicaELateralGrandeBloqueiam()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var avisos = AdminEstruturaService.ValidarProjecoes(
            [(a, "A", 0.1, 80), (b, "B", 0.5, 10)]);
        Assert.Single(avisos);
        var naoMonotonica = Assert.Throws<AdminEstruturaException>(() =>
            AdminEstruturaService.ValidarProjecoes([(a, "A", 0.5, 0), (b, "B", 0.4, 0)]));
        Assert.Equal("projecao_nao_monotonica", naoMonotonica.Codigo);
        var longe = Assert.Throws<AdminEstruturaException>(() =>
            AdminEstruturaService.ValidarProjecoes([(a, "A", 0.1, 301), (b, "B", 0.5, 0)]));
        Assert.Equal("parada_longe_do_tracado", longe.Codigo);
    }

    [Fact]
    public void DiffDeOcorrenciasIncluiExcluiEMove()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var c = Guid.NewGuid(); var d = Guid.NewGuid();
        var diff = AdminEstruturaService.CalcularDiff([a, b, c], [a, d, b]);
        Assert.Equal([d], diff.Incluir);
        Assert.Equal([c], diff.Excluir);
        Assert.Equal([b], diff.Mover);
        Assert.Equal(1, diff.Mantidas);
        // Circular com parada repetida casa pela ordem de aparicao.
        var circular = AdminEstruturaService.CalcularDiff([a, b, a], [a, b, a]);
        Assert.Empty(circular.Incluir);
        Assert.Empty(circular.Mover);
        Assert.Equal(3, circular.Mantidas);
    }

    [Fact]
    public void HashCanonicoEstavelESensivelAoConteudo()
    {
        var coordenadas = new[] { new Coordinate(-43.3, -22.9), new Coordinate(-43.2, -22.9) };
        var ocorrencias = new[] { (1, "P1", 0.1, 100.0, 5.0), (2, "P2", 0.9, 900.0, 5.0) };
        var hash = AdminEstruturaService.HashCanonico("LINEAR", coordenadas, ocorrencias);
        Assert.Equal(64, hash.Length);
        Assert.Equal(hash, AdminEstruturaService.HashCanonico("LINEAR", coordenadas, ocorrencias));
        Assert.NotEqual(hash, AdminEstruturaService.HashCanonico("CIRCULAR", coordenadas, ocorrencias));
        Assert.NotEqual(hash, AdminEstruturaService.HashCanonico("LINEAR", coordenadas,
            [(1, "P1", 0.1, 100.0, 5.0), (2, "P3", 0.9, 900.0, 5.0)]));
    }

    [Fact]
    public void DistanciaDoPinoEBloqueioDeDoisKm()
    {
        // 0,01 grau de latitude e cerca de 1,1 km; 0,03 passa de 2 km.
        Assert.InRange(AdminEstruturaService.DistanciaMetros(-22.9, -43.2, -22.89, -43.2),
            1000, 1200);
        Assert.True(AdminEstruturaService.DistanciaMetros(-22.9, -43.2, -22.87, -43.2) > 2000);
    }

    [Fact]
    public void AuditoriaMontadaComJsonParseado()
    {
        var resposta = AdminEstruturaService.MontarAuditoria(new AuditoriaAdminEstrutura
        {
            Id = Guid.NewGuid(), CriadoEmUtc = DateTimeOffset.UtcNow, Ator = "sessao",
            Acao = AcoesAuditoriaAdminEstrutura.ParadaLocalizacaoMovida,
            EntidadeTipo = "PARADA", EntidadeId = Guid.NewGuid(),
            Antes = "{\"latitude\":-22.9}", Depois = "{\"latitude\":-22.91}",
            Justificativa = "pino no lugar errado"
        });
        Assert.Equal(-22.9, resposta.Antes!.Value.GetProperty("latitude").GetDouble());
        Assert.Equal("sessao", resposta.Ator);
    }

    // Validacoes que nao dependem do banco recusam antes de conectar.
    [Fact]
    public async Task EscritasInvalidasRecusadasAntesDoBanco()
    {
        await using var db = Db();
        var service = new AdminEstruturaService(db);
        var semJustificativa = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.MoverParadaAsync(Guid.NewGuid(), new MoverParadaAdminRequest
            { Latitude = -22.9, Longitude = -43.2 }, "sessao"));
        Assert.Equal(400, semJustificativa.Status);
        var coordenada = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.MoverParadaAsync(Guid.NewGuid(), new MoverParadaAdminRequest
            { Latitude = -91, Longitude = -43.2, Justificativa = "correcao" }, "sessao"));
        Assert.Equal("coordenadas_invalidas", coordenada.Codigo);
        var modo = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.BuscarVersaoAsync(Guid.NewGuid(), "resumo"));
        Assert.Equal("modo_invalido", modo.Codigo);
        var ordenar = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.ListarLinhasAsync(null, null, null, null, null, null, "senha"));
        Assert.Equal(400, ordenar.Status);
        var proximas = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.ListarParadasProximasAsync(-22.9, -43.2, 99999, null));
        Assert.Equal("raio_invalido", proximas.Codigo);
    }

    [Fact]
    public async Task ExcecoesDeTarifaInvalidasRecusadasAntesDoBanco()
    {
        await using var db = Db();
        var service = new TarifaService(db, new TarifasStore(db));
        var fonte = await Assert.ThrowsAsync<TarifasException>(() =>
            service.ListarExcecoesAdminAsync(null, null, "OUTRA", null, null, null));
        Assert.Equal(400, fonte.Status);
        var ordenar = await Assert.ThrowsAsync<TarifasException>(() =>
            service.ListarExcecoesAdminAsync(null, null, null, null, null, "senha"));
        Assert.Equal(400, ordenar.Status);
        var pagina = await Assert.ThrowsAsync<TarifasException>(() =>
            service.ListarExcecoesAdminAsync(null, null, null, 0, null, null));
        Assert.Equal(400, pagina.Status);
    }

    [Fact]
    public void IconesDoCatalogoExpostosParaATela()
    {
        var controller = new AdminTarifasController(null!);
        var resposta = Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(
            controller.ListarIcones().Result);
        var icones = Assert.IsType<NoPonto.Application.DTOs.Tarifas.IconesTarifaAdminResposta>(
            resposta.Value);
        Assert.Equal(RegrasTarifarias.IconesDisponiveis, icones.Icones);
        Assert.Contains("hand-coins", icones.Icones);
        Assert.Contains("credit-card", icones.Icones);
    }

    // A consulta de linhas traduz para SQL com contagens e ordenacao
    // pela allowlist, sem campo livre. Ordenar pela propriedade
    // calculada do DTO nao traduz; a ordenacao vai sobre a entidade,
    // repetindo a contagem na chave, antes da projecao.
    [Fact]
    public void ConsultaDeLinhasTraduzParaSql()
    {
        using var db = Db();
        var service = new AdminEstruturaService(db);
        var campos = ConsultaAdmin.ParseOrdenacao("-qtdParadas,codigo",
            ["codigo", "nome", "modal", "qtdParadas"], "codigo");
        var sql = service.ProjetarLinhas(
            service.OrdenarLinhas(db.Linhas.AsNoTracking(), campos)
                .Skip(0).Take(50)).ToQueryString();
        Assert.Contains("ORDER BY", sql);
        Assert.Contains("LIMIT", sql);
    }

    [Fact]
    public void DuracaoDoTestePadraoELimites()
    {
        Assert.Equal(10, AdminEstruturaService.ValidarDuracaoTeste(null));
        Assert.Equal(1, AdminEstruturaService.ValidarDuracaoTeste(1));
        Assert.Equal(60, AdminEstruturaService.ValidarDuracaoTeste(60));
        foreach (var invalida in new[] { 0, -5, 61 })
        {
            var erro = Assert.Throws<AdminEstruturaException>(() =>
                AdminEstruturaService.ValidarDuracaoTeste(invalida));
            Assert.Equal(400, erro.Status);
            Assert.Equal("duracao_invalida", erro.Codigo);
        }
    }

    [Fact]
    public void TesteMontadoSoComEstadoCompleto()
    {
        var versao = Guid.NewGuid(); var anterior = Guid.NewGuid();
        var inicio = DateTimeOffset.UtcNow;
        Assert.Null(AdminEstruturaService.MontarTeste(null, null, null, null));
        var teste = AdminEstruturaService.MontarTeste(
            versao, anterior, inicio, inicio.AddMinutes(10));
        Assert.Equal(versao, teste!.VersaoId);
        Assert.Equal(anterior, teste.VersaoAnteriorId);
        Assert.Equal(inicio.AddMinutes(10), teste.ExpiraEmUtc);
        // Sem versao anterior (padrao nao tinha atual) tambem monta.
        Assert.Null(AdminEstruturaService.MontarTeste(
            versao, null, inicio, inicio.AddMinutes(10))!.VersaoAnteriorId);
    }

    [Fact]
    public void EncerrarTesteSoReverteSeAtualAindaEAVersaoEmTeste()
    {
        var teste = Guid.NewGuid(); var outra = Guid.NewGuid();
        Assert.True(AdminEstruturaService.DeveReverterTeste(teste, teste));
        // Atual trocada por outro caminho durante o teste: preserva.
        Assert.False(AdminEstruturaService.DeveReverterTeste(outra, teste));
        Assert.False(AdminEstruturaService.DeveReverterTeste(null, teste));
    }

    // Contrato do detalhe do padrao: campo teste presente, nulo fora
    // de teste e com versao/prazo durante o teste.
    [Fact]
    public void DetalheDoPadraoSerializaCampoTeste()
    {
        var versao = Guid.NewGuid();
        var detalhe = new PadraoDetalheEstruturaAdminResposta(
            Guid.NewGuid(), Guid.NewGuid(), "Ida", Guid.NewGuid(), "838", "Linha",
            Guid.NewGuid(), "Ônibus", "principal", "REGULAR", null, versao, []);
        var opcoes = new System.Text.Json.JsonSerializerOptions(
            System.Text.Json.JsonSerializerDefaults.Web);
        using var semTeste = System.Text.Json.JsonDocument.Parse(
            System.Text.Json.JsonSerializer.Serialize(detalhe, opcoes));
        Assert.Equal(System.Text.Json.JsonValueKind.Null,
            semTeste.RootElement.GetProperty("teste").ValueKind);

        var inicio = DateTimeOffset.UtcNow;
        var emTeste = detalhe with
        {
            Teste = new TestePadraoAdminResposta(
                versao, Guid.NewGuid(), inicio, inicio.AddMinutes(10))
        };
        using var comTeste = System.Text.Json.JsonDocument.Parse(
            System.Text.Json.JsonSerializer.Serialize(emTeste, opcoes));
        var teste = comTeste.RootElement.GetProperty("teste");
        Assert.Equal(versao, teste.GetProperty("versaoId").GetGuid());
        Assert.True(teste.TryGetProperty("versaoAnteriorId", out _));
        Assert.True(teste.TryGetProperty("iniciadoEmUtc", out _));
        Assert.True(teste.TryGetProperty("expiraEmUtc", out _));
    }

    // Escritas de teste invalidas recusam antes de conectar.
    [Fact]
    public async Task TesteInvalidoRecusadoAntesDoBanco()
    {
        await using var db = Db();
        var service = new AdminEstruturaService(db);
        var duracao = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.AtivarTesteVersaoAsync(Guid.NewGuid(), Guid.NewGuid(),
                new AtivarTesteVersaoPadraoAdminRequest
                { Justificativa = "testar traçado", DuracaoMinutos = 61 }, "sessao"));
        Assert.Equal("duracao_invalida", duracao.Codigo);
        var semJustificativa = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.ConfirmarTesteAsync(Guid.NewGuid(),
                new DecisaoTestePadraoAdminRequest(), "sessao"));
        Assert.Equal("justificativa_obrigatoria", semJustificativa.Codigo);
        var recusar = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.RecusarTesteAsync(Guid.NewGuid(),
                new DecisaoTestePadraoAdminRequest { Justificativa = "  " }, "sessao"));
        Assert.Equal(400, recusar.Status);
    }

    // A varredura de testes vencidos traduz para SQL filtrando pelo
    // prazo, sem carregar a tabela de padroes.
    [Fact]
    public void ConsultaDeTestesVencidosTraduzParaSql()
    {
        using var db = Db();
        var service = new AdminEstruturaService(db);
        var sql = service.ConsultaTestesVencidos(DateTimeOffset.UtcNow)
            .Take(50).ToQueryString();
        Assert.Contains("TesteExpiraEmUtc", sql);
        Assert.Contains("LIMIT", sql);
    }

    // Modelo e snapshot andam juntos: coluna nova sem migration
    // gerada reprova aqui, nao no deploy.
    [Fact]
    public void ModeloSemMudancaPendenteDeMigration()
    {
        using var db = Db();
        Assert.False(db.Database.HasPendingModelChanges());
    }

    // Mesmo cuidado nas excecoes de tarifa: valor e atualizadoEmUtc
    // vem de subconsulta e a ordenacao precisa traduzir.
    [Theory]
    [InlineData("-atualizadoEmUtc,codigo")]
    [InlineData("-valor,codigo")]
    public void ConsultaDeExcecoesTraduzParaSql(string ordenar)
    {
        using var db = Db();
        var service = new TarifaService(db, new TarifasStore(db));
        var campos = ConsultaAdmin.ParseOrdenacao(ordenar,
            ["atualizadoEmUtc", "codigo", "valor", "nome"], "-atualizadoEmUtc,codigo");
        var sql = service.ProjetarExcecoes(
            service.OrdenarExcecoes(db.Linhas.AsNoTracking(), campos)
                .Skip(0).Take(25)).ToQueryString();
        Assert.Contains("ORDER BY", sql);
        Assert.Contains("LIMIT", sql);
    }

    // Paradas ordena por coluna direta, mas a projecao carrega a
    // contagem distinta de padroes em subconsulta: ordenar sobre o
    // DTO projetado nao traduzia e a tela respondia 500 em producao.
    [Theory]
    [InlineData("nome")]
    [InlineData("-codigo,nome")]
    public void ConsultaDeParadasTraduzParaSql(string ordenar)
    {
        using var db = Db();
        var service = new AdminEstruturaService(db);
        var campos = ConsultaAdmin.ParseOrdenacao(ordenar,
            ["nome", "codigo"], "nome");
        var sql = service.ProjetarParadas(
            service.OrdenarParadas(db.Paradas.AsNoTracking(), campos)
                .Skip(0).Take(50)).ToQueryString();
        Assert.Contains("ORDER BY", sql);
        Assert.Contains("LIMIT", sql);
    }
}
