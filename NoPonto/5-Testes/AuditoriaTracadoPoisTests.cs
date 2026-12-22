using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;
using NoPonto.API.Controllers;
using NoPonto.API.Middlewares;
using NoPonto.Application.AdminEstrutura;
using NoPonto.Application.DTOs.Compartilhado;
using NoPonto.Application.DTOs.EstruturaAdmin;
using NoPonto.Application.DTOs.PoisPublicos;
using NoPonto.Application.Pois;
using NoPonto.Data.Repositories;
using NoPonto.Domain.Entities;
using Xunit;

namespace NoPonto.Tests;

// Auditoria de tracado, semaforos por trecho, POI atras de flag e
// importacao em lote, sem banco: categorias fechadas, hash estavel,
// leitura de campos do lote, ordenacao traduzindo para SQL em todas
// as chaves, rotas admin exigindo chave e flag desligada recusando.
public sealed class AuditoriaTracadoPoisTests
{
    private static TransporteDbContext Db() => new(new DbContextOptionsBuilder<TransporteDbContext>()
        .UseNpgsql("Host=localhost;Database=not-opened", x => x.UseNetTopologySuite()).Options);

    [Theory]
    [InlineData("GET", "/admin/estrutura/auditoria-tracado/resumo")]
    [InlineData("GET", "/admin/estrutura/auditoria-tracado/problemas")]
    [InlineData("GET", "/admin/estrutura/auditoria-tracado/locais")]
    [InlineData("POST", "/admin/estrutura/auditoria-tracado/problemas/00000000-0000-0000-0000-000000000000/aceitar")]
    [InlineData("POST", "/admin/estrutura/importacoes")]
    [InlineData("POST", "/admin/estrutura/importacoes/00000000-0000-0000-0000-000000000000/aplicar")]
    [InlineData("GET", "/admin/pois")]
    [InlineData("PUT", "/admin/pois/00000000-0000-0000-0000-000000000000")]
    [InlineData("GET", "/admin/pois/por-padrao-versao/00000000-0000-0000-0000-000000000000")]
    public void RotasNovasExigemChaveAdmin(string metodo, string rota) =>
        Assert.True(RotasAdministrativas.ExigeChaveAdmin(metodo, rota));

    [Fact]
    public void LeituraPublicaDePoiNaoExigeChaveAdmin() =>
        Assert.False(RotasAdministrativas.ExigeChaveAdmin(
            "GET", "/pois/por-padrao-versao/00000000-0000-0000-0000-000000000000"));

    [Fact]
    public void CategoriasFechadasComRaioPorTipo()
    {
        Assert.Equal(800, CategoriasPoi.Buscar("shopping")!.RaioMetros);
        Assert.Equal(800, CategoriasPoi.Buscar("hospital")!.RaioMetros);
        Assert.Equal(300, CategoriasPoi.Buscar("farmacia")!.RaioMetros);
        Assert.Equal(300, CategoriasPoi.Buscar("supermercado")!.RaioMetros);
        Assert.Equal(1, CategoriasPoi.Buscar("universidade")!.Prioridade);
        Assert.Equal(2, CategoriasPoi.Buscar("clinica_upa")!.Prioridade);
        // Ruido fora da lista: nao entra nem por importacao.
        Assert.Null(CategoriasPoi.Buscar("posto_combustivel"));
        Assert.Null(CategoriasPoi.Buscar("conveniencia"));
        Assert.Null(CategoriasPoi.Buscar("loja"));
        Assert.Null(CategoriasPoi.Buscar(null));
    }

    // Regressao do 504 ao aplicar lote de POIs: o recalculo ligava
    // POI x parada so com ST_DWithin em geography, cast que derrota
    // os indices GiST de geometry e comparava cada POI com todas
    // as paradas. O SQL precisa do pre-filtro em geometry (&& com
    // ST_Expand e ST_DWithin em graus, sem cast) antes da
    // confirmacao exata em geography com o raio da categoria.
    [Fact]
    public void RecalculoPoiParadaUsaPreFiltroGeometryEConfirmacaoGeography()
    {
        var sql = AdminEstruturaService.SqlRecalculoLigacoesPoiParada();
        Assert.Contains(
            "s.\"Localizacao\" && ST_Expand(", sql);
        Assert.Contains(
            "ST_DWithin(p.\"Localizacao\", s.\"Localizacao\",", sql);
        Assert.Contains(
            "ST_DWithin(p.\"Localizacao\"::geography,", sql);
        Assert.Contains("s.\"Localizacao\"::geography, p.\"RaioMetros\")", sql);
        // Raio de cada categoria e filtros de sempre preservados.
        foreach (var categoria in CategoriasPoi.Todas)
            Assert.Contains(
                $"WHEN '{categoria.Categoria}' THEN {categoria.RaioMetros}", sql);
        Assert.Contains("ELSE 300 END", sql);
        Assert.Contains("\"StatusCuradoria\" <> 'OCULTO'", sql);
        Assert.Contains("DELETE FROM \"PoiParadas\";", sql);
    }

    // O pre-filtro em graus nao pode cortar parada dentro do raio:
    // convertido de volta com os metros por grau reais da latitude
    // (longitude e o eixo menor), ele cobre o raio de toda
    // categoria no Rio e com folga ate latitude 35.
    [Theory]
    [InlineData(22.9)]
    [InlineData(35.0)]
    public void MargemDoPreFiltroPoiCobreORaioEmMetros(double latitude)
    {
        var metrosPorGrauLongitude =
            111_320 * Math.Cos(latitude * Math.PI / 180);
        var metrosPorGrauLatitude = 110_574;
        foreach (var categoria in CategoriasPoi.Todas)
        {
            var raioGraus = categoria.RaioMetros
                / AdminEstruturaService.MetrosPorGrauPreFiltroPoi;
            Assert.True(raioGraus * metrosPorGrauLongitude
                >= categoria.RaioMetros);
            Assert.True(raioGraus * metrosPorGrauLatitude
                >= categoria.RaioMetros);
        }
    }

    [Fact]
    public void GravidadeDoLoteNormalizaENivelOrdena()
    {
        Assert.Equal("FORTE", GravidadesProblemaTracado.Normalizar("forte"));
        Assert.Equal("MEDIO", GravidadesProblemaTracado.Normalizar("medio"));
        Assert.Equal("DETALHE", GravidadesProblemaTracado.Normalizar(" DETALHE "));
        Assert.Null(GravidadesProblemaTracado.Normalizar("grave"));
        Assert.True(GravidadesProblemaTracado.Nivel("FORTE")
            > GravidadesProblemaTracado.Nivel("MEDIO"));
        Assert.True(GravidadesProblemaTracado.Nivel("MEDIO")
            > GravidadesProblemaTracado.Nivel("DETALHE"));
    }

    [Fact]
    public void HashDoProblemaEstavelESensivelAoTrecho()
    {
        var versao = Guid.NewGuid();
        var hash = AdminEstruturaService.HashProblemaTracado(
            versao, 24080, 25030, -23.014921, -43.526883);
        // Mesma medicao com ruido de poucos metros cai no mesmo hash,
        // para o aceite sobreviver a reimportacao.
        Assert.Equal(hash, AdminEstruturaService.HashProblemaTracado(
            versao, 24083, 25027, -23.0149214, -43.5268826));
        Assert.NotEqual(hash, AdminEstruturaService.HashProblemaTracado(
            versao, 1000, 1900, -23.014921, -43.526883));
        Assert.NotEqual(hash, AdminEstruturaService.HashProblemaTracado(
            Guid.NewGuid(), 24080, 25030, -23.014921, -43.526883));
        Assert.Equal(64, hash.Length);
    }

    [Fact]
    public void ClasseComplementarNormalizaEJaForaViraMarca()
    {
        Assert.Equal((ClassesProblemaTracado.CorteProvavel, false),
            ClassesProblemaTracado.Normalizar("corte-provavel"));
        Assert.Equal((ClassesProblemaTracado.SemConexaoNaMalha, false),
            ClassesProblemaTracado.Normalizar("sem-conexao-na-malha"));
        Assert.Equal((ClassesProblemaTracado.ForaDaRua, true),
            ClassesProblemaTracado.Normalizar("ja-fora-do-detalhe"));
        Assert.Equal((ClassesProblemaTracado.ForaDaRua, false),
            ClassesProblemaTracado.Normalizar(null));
        Assert.Null(ClassesProblemaTracado.Normalizar("outra"));
    }

    [Fact]
    public void LocalAgrupaCentrosProximosESeparaDistantes()
    {
        // SV866 e SN884 no Magarca caem no mesmo local; Grota Funda nao.
        var magarca = ClassesProblemaTracado.LocalChaveDe(-22.968412, -43.621391);
        Assert.Equal(magarca,
            ClassesProblemaTracado.LocalChaveDe(-22.968231, -43.621513));
        Assert.NotEqual(magarca,
            ClassesProblemaTracado.LocalChaveDe(-23.0155, -43.5227));
    }

    [Fact]
    public void GravidadeDerivadaDoCorteColadoNaRua()
    {
        // SV866 no Magarca: 7,1 m da rua, razao 3,19, excesso 219 m.
        Assert.Equal("FORTE", AdminEstruturaService.GravidadeDerivada(
            ClassesProblemaTracado.CorteProvavel, 7.1, 3.194, 219.4));
        Assert.Equal("MEDIO", AdminEstruturaService.GravidadeDerivada(
            ClassesProblemaTracado.SemConexaoNaMalha, 10, 3.2, 220));
        Assert.Equal("DETALHE", AdminEstruturaService.GravidadeDerivada(
            ClassesProblemaTracado.CorteProvavel, 8, 1.33, 33));
        Assert.Equal("FORTE", AdminEstruturaService.GravidadeDerivada(
            ClassesProblemaTracado.ForaDaRua, 105.7, null, null));
    }

    [Fact]
    public void CamposDoLoteLeemGrafiaDaVarredura()
    {
        using var documento = JsonDocument.Parse("""
            {
              "linha": "884", "sentido": "Sepetiba", "ordemDe": 1, "ordemAte": 2,
              "semaforos": 9, "centroLat": -22.9, "centroLon": -43.6,
              "provavelViaInterna": true, "osmId": 12345678901,
              "padraoVersaoId": "6a5bff70-b3c4-43ee-9db6-cc4064e854c5"
            }
            """);
        var item = documento.RootElement;
        Assert.Equal("884", AdminEstruturaService.TextoDoItem(item, "linha", "codigoLinha"));
        Assert.Equal(9, AdminEstruturaService.NumeroDoItem(item, "quantidade", "semaforos"));
        Assert.Equal(-22.9, AdminEstruturaService.NumeroDoItem(item, "centroLatitude", "centroLat"));
        Assert.True(AdminEstruturaService.BooleanoDoItem(item, "provavelViaInterna"));
        Assert.Equal(12345678901d, AdminEstruturaService.NumeroDoItem(item, "osmId"));
        Assert.Equal(Guid.Parse("6a5bff70-b3c4-43ee-9db6-cc4064e854c5"),
            AdminEstruturaService.GuidDoItem(item, "padraoVersaoId"));
        Assert.Null(AdminEstruturaService.NumeroDoItem(item, "inexistente"));
    }

    [Fact]
    public void DataDoLoteComOffsetLocalNormalizaParaUtc()
    {
        using var documento = JsonDocument.Parse("""
            {"geradoEm": "2026-12-22T01:52:08-03:00"}
            """);
        var data = AdminEstruturaService.DataDoItem(
            documento.RootElement, "geradoEm");
        Assert.Equal(
            new DateTimeOffset(2026, 12, 22, 4, 52, 8, TimeSpan.Zero), data);
        Assert.Equal(TimeSpan.Zero, data!.Value.Offset);
    }

    [Fact]
    public void GeometriaDoLoteExigeLineStringValida()
    {
        using var valido = JsonDocument.Parse("""
            {"geometriaTrecho": {"type": "LineString",
             "coordinates": [[-43.5, -23.0], [-43.51, -23.01]]}}
            """);
        var linha = AdminEstruturaService.LinhaDoItem(valido.RootElement, "geometriaTrecho");
        Assert.NotNull(linha);
        Assert.Equal(4326, linha!.SRID);
        Assert.Equal(2, linha.Coordinates.Length);

        using var invalido = JsonDocument.Parse("""
            {"geometriaTrecho": {"type": "Point", "coordinates": [-43.5, -23.0]}}
            """);
        Assert.Null(AdminEstruturaService.LinhaDoItem(
            invalido.RootElement, "geometriaTrecho"));
        Assert.Null(AdminEstruturaService.LinhaDoItem(
            invalido.RootElement, "geometriaRuaSugerida"));
    }

    // Desenho reto para leste com vertice a cada ~100 m, 1 km no
    // total: base do recorte que o detalhe deriva quando o lote nao
    // traz geometria do trecho.
    private static LineString LinhaRetaUmKm()
    {
        var passoLon = 100 / (111_320 * Math.Cos(-23 * Math.PI / 180));
        return new LineString(Enumerable.Range(0, 11)
            .Select(i => new Coordinate(-43.5 + i * passoLon, -23.0)).ToArray())
        { SRID = 4326 };
    }

    private static double Comprimento(LineString linha) =>
        linha.Coordinates.Zip(linha.Coordinates.Skip(1), (a, b) =>
            AdminEstruturaService.DistanciaMetros(a.Y, a.X, b.Y, b.X)).Sum();

    [Fact]
    public void RecorteDoTrechoTemMargemEBordasInterpoladas()
    {
        var desenho = LinhaRetaUmKm();
        var recorte = AdminEstruturaService.RecortarGeometriaTrecho(
            desenho, Comprimento(desenho), 300, 500, -23.0, -43.5);
        Assert.NotNull(recorte);
        // 200 m de problema + 60 m de contexto de cada lado.
        Assert.Equal(320, Comprimento(recorte!), 0);
        // Borda interpolada + vertices de 300/400/500 + borda final.
        Assert.Equal(5, recorte!.Coordinates.Length);
        Assert.True(recorte.Coordinates[0].X > desenho.Coordinates[2].X
            && recorte.Coordinates[0].X < desenho.Coordinates[3].X);
        Assert.True(recorte.Coordinates[^1].X > desenho.Coordinates[5].X
            && recorte.Coordinates[^1].X < desenho.Coordinates[6].X);
    }

    [Fact]
    public void RecorteDoTrechoNaoPassaDasPontas()
    {
        var desenho = LinhaRetaUmKm();
        var recorte = AdminEstruturaService.RecortarGeometriaTrecho(
            desenho, Comprimento(desenho), 30, 970, -23.0, -43.5);
        Assert.NotNull(recorte);
        Assert.Equal(desenho.Coordinates[0].X, recorte!.Coordinates[0].X, 9);
        Assert.Equal(desenho.Coordinates[^1].X, recorte.Coordinates[^1].X, 9);
        Assert.Equal(Comprimento(desenho), Comprimento(recorte), 0);
    }

    [Fact]
    public void RecorteSemInicioFimValidosUsaJanelaDoPiorPonto()
    {
        var desenho = LinhaRetaUmKm();
        var meio = desenho.Coordinates[5];
        foreach (var (inicio, fim) in new[]
                 { (double.NaN, double.NaN), (600d, 400d), (5000d, 5100d) })
        {
            var recorte = AdminEstruturaService.RecortarGeometriaTrecho(
                desenho, Comprimento(desenho), inicio, fim,
                meio.Y + 0.0002, meio.X);
            Assert.NotNull(recorte);
            // Janela de 150 m para cada lado do pior ponto projetado.
            Assert.Equal(300, Comprimento(recorte!), 0);
            Assert.True(recorte!.Coordinates[0].X < meio.X
                && recorte.Coordinates[^1].X > meio.X);
        }
    }

    [Fact]
    public void RecorteEscalaPeloComprimentoGravado()
    {
        var desenho = LinhaRetaUmKm();
        // Comprimento gravado o dobro do desenho: inicio/fim na escala
        // gravada caem na metade na geometria.
        var recorte = AdminEstruturaService.RecortarGeometriaTrecho(
            desenho, Comprimento(desenho) * 2, 600, 1000, -23.0, -43.5);
        Assert.NotNull(recorte);
        Assert.Equal(320, Comprimento(recorte!), 0);
    }

    [Fact]
    public void RecorteDeGeometriaInvalidaRetornaNull()
    {
        Assert.Null(AdminEstruturaService.RecortarGeometriaTrecho(
            null, 1000, 0, 100, -23.0, -43.5));
        // LineString de um ponto nem constroi no NetTopologySuite;
        // o vazio e a forma invalida que chega ate o recorte.
        Assert.Null(AdminEstruturaService.RecortarGeometriaTrecho(
            new LineString([]),
            1000, 0, 100, -23.0, -43.5));
        Assert.Null(AdminEstruturaService.RecortarGeometriaTrecho(
            new LineString([new Coordinate(-43.5, -23.0),
                new Coordinate(-43.5, -23.0)]),
            1000, 0, 100, -23.0, -43.5));
    }

    // Ordenar sobre a entidade antes de projetar, em todas as chaves
    // da allowlist: a aba Paradas quebrou em producao por ordenar
    // sobre o DTO, entao cada chave nova prova traducao para SQL.
    [Theory]
    [InlineData("-gravidade,-score")]
    [InlineData("gravidade")]
    [InlineData("-extensao")]
    [InlineData("-distanciaMaxima,linha")]
    [InlineData("-razao,-excesso")]
    [InlineData("linha,-atualizadoEmUtc")]
    public void ConsultaDeProblemasTraduzParaSql(string ordenar)
    {
        using var db = Db();
        var service = new AdminEstruturaService(db);
        var campos = ConsultaAdmin.ParseOrdenacao(ordenar,
            ["gravidade", "score", "extensao", "distanciaMaxima", "razao", "excesso",
             "linha", "atualizadoEmUtc"],
            "-gravidade,-score");
        var sql = service.ProjetarProblemasTracado(
            service.OrdenarProblemasTracado(
                service.FiltrarProblemasTracado("tunel", "forte", "aberto",
                    null, null, false, true, "corte-provavel", null, false), campos)
                .Skip(0).Take(50)).ToQueryString();
        Assert.Contains("ORDER BY", sql);
        Assert.Contains("LIMIT", sql);
    }

    [Theory]
    [InlineData("prioridade,nome")]
    [InlineData("-atualizadoEmUtc")]
    [InlineData("categoria,-nome")]
    public void ConsultaDePoisAdminTraduzParaSql(string ordenar)
    {
        using var db = Db();
        var service = new AdminEstruturaService(db);
        var campos = ConsultaAdmin.ParseOrdenacao(ordenar,
            ["nome", "categoria", "prioridade", "atualizadoEmUtc"], "prioridade,nome");
        var sql = service.ProjetarPoisAdmin(
            service.OrdenarPoisAdmin(
                service.FiltrarPoisAdmin("mercado", "supermercado", "ativo", "osm", null),
                campos).Skip(0).Take(50)).ToQueryString();
        Assert.Contains("ORDER BY", sql);
        Assert.Contains("LIMIT", sql);
    }

    [Fact]
    public void ConsultaPublicaDePoiTraduzParaSql()
    {
        using var db = Db();
        var service = new PoisPublicosService(db,
            Options.Create(new PoisOptions { Enabled = true }));
        var sql = service.ConsultaPorPadraoVersao(Guid.NewGuid(), "shopping")
            .Take(300).ToQueryString();
        Assert.Contains("ORDER BY", sql);
        Assert.Contains("PoiParadas", sql);
    }

    [Fact]
    public void ConsultaAdminDePoiPorLinhaTraduzParaSql()
    {
        using var db = Db();
        var service = new PoisPublicosService(db);
        var sql = service.ConsultaPorPadraoVersao(Guid.NewGuid(), null, admin: true)
            .Take(1000).ToQueryString();
        Assert.Contains("ORDER BY", sql);
        Assert.Contains("SUMIDO_OSM", sql);
    }

    [Fact]
    public async Task PoiAdminPorLinhaNaoDependeDaFlagPublica()
    {
        using var db = Db();
        var service = new PoisPublicosService(db);
        Assert.False(service.Habilitado);
        // Categoria fora da lista recusa antes do banco; se a flag
        // barrasse a leitura admin, o erro seria pois_desligados.
        var erro = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.PorPadraoVersaoAdminAsync(
                Guid.NewGuid(), "posto_combustivel", null));
        Assert.Equal(400, erro.Status);
        Assert.Equal("categoria_invalida", erro.Codigo);
    }

    [Fact]
    public async Task PoiPublicoDesligadoResponde404SemBanco()
    {
        using var db = Db();
        var service = new PoisPublicosService(db);
        Assert.False(service.Habilitado);
        var erro = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.PorPadraoVersaoAsync(Guid.NewGuid(), null, null));
        Assert.Equal(404, erro.Status);
        Assert.Equal("pois_desligados", erro.Codigo);
    }

    [Fact]
    public async Task PoiPublicoCategoriaForaDaListaRecusada()
    {
        using var db = Db();
        var service = new PoisPublicosService(db,
            Options.Create(new PoisOptions { Enabled = true }));
        var erro = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.PorPadraoVersaoAsync(Guid.NewGuid(), "posto_combustivel", null));
        Assert.Equal(400, erro.Status);
    }

    [Fact]
    public async Task LoteTipoInvalidoRecusadoAntesDoBanco()
    {
        using var db = Db();
        var service = new AdminEstruturaService(db);
        using var documento = JsonDocument.Parse("""{"problemas": []}""");
        var erro = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.CriarLoteImportacaoAsync(new NovoLoteImportacaoAdminRequest
            {
                Tipo = "OUTRO",
                Payload = documento.RootElement.Clone()
            }, "chave"));
        Assert.Equal(400, erro.Status);
        Assert.Equal("tipo_lote_invalido", erro.Codigo);
    }

    [Fact]
    public async Task DecisaoSemJustificativaRecusadaAntesDoBanco()
    {
        using var db = Db();
        var service = new AdminEstruturaService(db);
        var erro = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.AceitarProblemaTracadoAsync(Guid.NewGuid(),
                new DecisaoProblemaTracadoAdminRequest { Justificativa = " " }, "chave"));
        Assert.Equal(400, erro.Status);
    }

    [Fact]
    public async Task PoiManualInvalidoRecusadoAntesDoBanco()
    {
        using var db = Db();
        var service = new AdminEstruturaService(db);
        var erro = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.CriarPoiManualAdminAsync(new NovoPoiManualAdminRequest
            {
                Nome = "Posto da esquina",
                Categoria = "posto_combustivel",
                Latitude = -22.9,
                Longitude = -43.6
            }, "chave"));
        Assert.Equal(400, erro.Status);
        Assert.Equal("categoria_invalida", erro.Codigo);
    }

    [Fact]
    public void SemaforosViajamNaCelulaDoMapaDeTrechos()
    {
        var celula = new TrechoAgregadoLeitura(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            12, 13, 1000, 1380, 0.25, 0.345, 4000,
            "util", "pico_manha", 4, 400, 40800) { Semaforos = 3 };
        var dto = TrechoMapaDto.De(celula);
        Assert.Equal(3, dto.Semaforos);
        var json = JsonSerializer.Serialize(dto,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        Assert.Contains("\"semaforos\":3", json);
        // Sem contagem importada e nulo, nao zero.
        var semContagem = TrechoMapaDto.De(celula with { Semaforos = null });
        Assert.Null(semContagem.Semaforos);
    }

    [Fact]
    public void ModeloSemMudancaPendenteDeMigration()
    {
        using var db = Db();
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
