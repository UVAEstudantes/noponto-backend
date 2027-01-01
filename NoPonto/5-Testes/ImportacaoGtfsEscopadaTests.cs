using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using NoPonto.Application.GTFS;
using NoPonto.Data.Repositories;
using NoPonto.Data.Tarifas;
using NoPonto.Domain.Entities;
using Xunit;

namespace NoPonto.Tests;

public sealed class ImportacaoGtfsEscopadaTests
{
    private static readonly Guid Fonte = Guid.Parse("00000000-0000-0000-0000-000000000011");
    private static readonly Guid Linha = Guid.Parse("00000000-0000-0000-0000-000000000012");

    [Theory]
    [InlineData("A2", "700", "BUS")]
    [InlineData("B2", "200", "BUS")]
    [InlineData("B2", "702", "UNKNOWN")]
    [InlineData("20001", "702", "BRT")]
    public void AgenciaA2B2ViraOnibusENuncaBrt(string agencia, string tipo, string esperado)
    {
        var rota = new GtfsRoute("O0860AAA0A", "860") { AgencyId = agencia, RouteType = tipo };
        var linhas = GtfsDatarioPlanPersister.PlanMissingRouteEvidence(
            [rota], Fonte, new Dictionary<string, Guid> { [rota.RouteId] = Linha }, []);
        Assert.Equal($"O0860AAA0A:{esperado}",
            Assert.Single(linhas, x => x.Tipo == "ROUTE_ORIGIN_V1").ExternalId);
    }

    [Fact]
    public void EvidenciaUnknownAntigaSobeParaBusSemDuplicar()
    {
        var rota = new GtfsRoute("O0860AAA0A", "860") { AgencyId = "B2", RouteType = "700" };
        var existentes = new[]
        {
            new LinhaIdentidadeExterna
            {
                Id = Guid.NewGuid(), LinhaId = Linha, FonteEstruturalId = Fonte,
                Tipo = "ROUTE_AGENCY", ExternalId = "O0860AAA0A:B2"
            },
            new LinhaIdentidadeExterna
            {
                Id = Guid.NewGuid(), LinhaId = Linha, FonteEstruturalId = Fonte,
                Tipo = "ROUTE_ORIGIN_V1", ExternalId = "O0860AAA0A:UNKNOWN"
            }
        };
        var novas = GtfsDatarioPlanPersister.PlanMissingRouteEvidence(
            [rota], Fonte, new Dictionary<string, Guid> { [rota.RouteId] = Linha }, existentes);
        Assert.Empty(novas);
        Assert.Equal("O0860AAA0A:BUS", existentes[1].ExternalId);
    }

    [Fact]
    public void ParserLeAgenciaTarifaEFeedInfoOpcionais()
    {
        using var stream = new MemoryStream(PacoteGtfs());
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        using var gtfs = new MemoryStream();
        using (var saida = new ZipArchive(gtfs, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in zip.Entries.Where(x => x.FullName.StartsWith("gtfs/")))
            {
                var destino = saida.CreateEntry(entry.Name);
                using var origem = entry.Open();
                using var destinoStream = destino.Open();
                origem.CopyTo(destinoStream);
            }
        }
        gtfs.Position = 0;
        var feed = new GtfsFeedParser().Parse(gtfs);
        Assert.Contains(feed.Agencies, x => x.AgencyId == "B2" && x.AgencyName == "TUSE");
        Assert.Contains(feed.FareAttributes, x => x.Price == 5.00m && x.CurrencyType == "BRL");
        Assert.Contains(feed.FareRules, x => x.RouteId == "O0860AAA0A");
        Assert.Equal("2027-01-01", feed.FeedInfo?.FeedVersion);
    }

    // Integracao em PostgreSQL descartavel explicito, como os demais
    // testes estruturais: sem a variavel, o teste nao roda.
    [Fact]
    public async Task PostgresDescartavel_DryRunNaoGravaEAplicarEhIdempotente_QuandoConfigurado()
    {
        var conexao = Environment.GetEnvironmentVariable("GTFS_ESCOPADO_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(conexao)) return;
        var opcoes = new DbContextOptionsBuilder<TransporteDbContext>()
            .UseNpgsql(conexao, x => x.UseNetTopologySuite()).Options;
        await using var db = new TransporteDbContext(opcoes);
        await db.Database.MigrateAsync();
        Assert.Equal(0, await db.Linhas.CountAsync());

        var onibus = new Modal { Id = Guid.NewGuid(), Nome = "Ônibus" };
        var brt = new Modal { Id = Guid.NewGuid(), Nome = "BRT" };
        var fora = new Linha
        {
            Id = Guid.NewGuid(), ModalId = onibus.Id, Codigo = "999", Nome = "Fora do pacote"
        };
        var sentidoFora = new Sentido { Id = Guid.NewGuid(), LinhaId = fora.Id, Nome = "Ida" };
        var padraoFora = new PadraoOperacional
        {
            Id = Guid.NewGuid(), SentidoId = sentidoFora.Id, Chave = "FORA", TipoServico = "GTFS"
        };
        var versaoFora = new PadraoVersao
        {
            Id = Guid.NewGuid(), PadraoOperacionalId = padraoFora.Id, Numero = 1,
            Geometria = new LineString([new(-43.30, -22.90), new(-43.20, -22.90)]) { SRID = 4326 },
            Topologia = TopologiasPadrao.Linear, ComprimentoMetros = 1000,
            HashEstrutural = new string('a', 64), MetodoConstrucao = "FIXTURE", Confianca = 1,
            AlgoritmoVersao = "FIXTURE", ResultadoValidacao = ResultadosValidacaoPadrao.Valida,
            Relatorio = "{}", CriadoEmUtc = DateTimeOffset.UtcNow
        };
        padraoFora.VersaoAtualId = versaoFora.Id;
        var poi = new Poi
        {
            Id = Guid.NewGuid(), Nome = "Mercado teste", Categoria = "supermercado",
            Localizacao = new Point(-43.5001, -22.9001) { SRID = 4326 }
        };
        db.AddRange(onibus, brt, fora, sentidoFora, padraoFora, versaoFora, poi);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var servico = new ImportacaoGtfsEscopadaService(db, new GtfsFeedParser(),
            new GtfsDatarioPlanPersister(db), new GtfsDatarioPublicationService(db),
            new TarifasStore(db));
        var pacote = PacoteGtfs();
        var sha = Convert.ToHexString(SHA256.HashData(pacote)).ToLowerInvariant();

        var divergente = PacoteGtfs(codigoManifesto860: "861");
        var shaDivergente = Convert.ToHexString(SHA256.HashData(divergente)).ToLowerInvariant();
        var dryDivergente = await servico.DryRunAsync(divergente, shaDivergente);
        Assert.False(dryDivergente.PodeAplicar);
        Assert.Contains(dryDivergente.Bloqueios, x => x.Contains("manifesto"));

        var dry = await servico.DryRunAsync(pacote, sha);
        Assert.True(dry.PodeAplicar, string.Join("; ", dry.Bloqueios));
        Assert.Equal(2, dry.Resumo.RotasNovas);
        Assert.Equal(1, await db.Linhas.CountAsync());
        Assert.Equal(0, await db.ImportacoesEstruturais.CountAsync());

        var aplicado = await servico.AplicarAsync(pacote, sha, dry.PreparacaoHash, "chave");
        Assert.True(aplicado.PodeAplicar, string.Join("; ", aplicado.Bloqueios));
        Assert.NotNull(aplicado.ImportacaoId);
        db.ChangeTracker.Clear();

        var linha860 = await db.Linhas.Include(x => x.Modal).SingleAsync(x => x.Codigo == "860");
        Assert.Equal("Ônibus", linha860.Modal.Nome);
        Assert.Equal("TUSE", linha860.Consorcio);
        var linhaBrt = await db.Linhas.Include(x => x.Modal).SingleAsync(x => x.Codigo == "51");
        Assert.Equal("BRT", linhaBrt.Modal.Nome);
        Assert.Equal("brt", linhaBrt.TipoRota);
        var tarifa = await db.Tarifas.SingleAsync(x => x.LinhaId == linha860.Id);
        Assert.Equal(5.00m, tarifa.Valor);
        Assert.Equal("GTFS_SMTR", tarifa.Fonte);
        Assert.Equal(versaoFora.Id, await db.PadroesOperacionais
            .Where(x => x.Id == padraoFora.Id).Select(x => x.VersaoAtualId).SingleAsync());
        Assert.True(await db.PoiParadas.AnyAsync(x => x.PoiId == poi.Id));
        Assert.Equal(2, await db.AuditoriaAdminEstrutura.CountAsync(
            x => x.Acao == AcoesAuditoriaAdminEstrutura.ImportacaoGtfsEscopadaAplicada));
        var totalLinhas = await db.Linhas.CountAsync();

        var repetido = await servico.AplicarAsync(pacote, sha, dry.PreparacaoHash, "chave");
        Assert.True(repetido.JaExistia);
        Assert.Equal(totalLinhas, await db.Linhas.CountAsync());

        // Tarifa manual posterior nao e sobrescrita por reaplicar o pacote.
        var tarifaManual = await db.Tarifas.SingleAsync(x => x.LinhaId == linha860.Id);
        tarifaManual.Valor = 6.00m;
        tarifaManual.Fonte = "MANUAL";
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var dryManual = await servico.DryRunAsync(pacote, sha);
        Assert.Equal(1, dryManual.Resumo.TarifasPreservadas);
        var repetidoManual = await servico.AplicarAsync(
            pacote, sha, dryManual.PreparacaoHash, "chave");
        Assert.True(repetidoManual.JaExistia);
        Assert.Equal(6.00m, await db.Tarifas.Where(x => x.LinhaId == linha860.Id)
            .Select(x => x.Valor).SingleAsync());
    }

    private static byte[] PacoteGtfs(string codigoManifesto860 = "860")
    {
        var arquivos = new Dictionary<string, string>
        {
            ["gtfs/agency.txt"] = "agency_id,agency_name\nB2,TUSE\n20001,MOBI-Rio\n",
            ["gtfs/routes.txt"] =
                "route_id,agency_id,route_short_name,route_long_name,route_type\n" +
                "O0860AAA0A,B2,860,Cabritos x Terminal Magarca,700\n" +
                "BRT51,20001,51,Deodoro x Recreio,702\n",
            ["gtfs/trips.txt"] =
                "route_id,service_id,trip_id,direction_id,shape_id,trip_headsign\n" +
                "O0860AAA0A,S1,T860,0,SH860,Terminal Magarca\n" +
                "BRT51,S1,T51,0,SH51,Recreio\n",
            ["gtfs/stop_times.txt"] =
                "trip_id,stop_id,stop_sequence,shape_dist_traveled\n" +
                "T860,S1,1,0\nT860,S2,2,1000\nT51,T1,1,0\nT51,T2,2,1000\n",
            ["gtfs/stops.txt"] =
                "stop_id,stop_name,stop_lat,stop_lon,location_type,parent_station,platform_code\n" +
                "S1,Cabritos,-22.9000,-43.5000,,,\n" +
                "S2,Terminal Magarca,-22.9100,-43.5100,,,\n" +
                "T1,Deodoro,-22.8800,-43.3800,,,\n" +
                "T2,Recreio,-23.0100,-43.4800,,,\n",
            ["gtfs/shapes.txt"] =
                "shape_id,shape_pt_sequence,shape_pt_lat,shape_pt_lon,shape_dist_traveled\n" +
                "SH860,1,-22.9000,-43.5000,0\nSH860,2,-22.9100,-43.5100,1000\n" +
                "SH51,1,-22.8800,-43.3800,0\nSH51,2,-23.0100,-43.4800,1000\n",
            ["gtfs/fare_attributes.txt"] =
                "fare_id,price,currency_type,payment_method,transfers,agency_id\n" +
                "F860,5.00,BRL,0,,B2\nF51,5.00,BRL,0,,20001\n",
            ["gtfs/fare_rules.txt"] = "fare_id,route_id\nF860,O0860AAA0A\nF51,BRT51\n",
            ["gtfs/feed_info.txt"] =
                "feed_publisher_name,feed_version,feed_start_date,feed_end_date\n" +
                "SMTR,2027-01-01,20270101,20271231\n",
            ["manifesto.json"] =
                "{\"formato\":\"noponto-gtfs-pacote-v1\",\"rotas\":[" +
                $"{{\"routeId\":\"O0860AAA0A\",\"codigo\":\"{codigoManifesto860}\",\"classificacao\":\"nova_provavel\"}}," +
                "{\"routeId\":\"BRT51\",\"codigo\":\"51\",\"classificacao\":\"nova_provavel\"}]}"
        };
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (nome, conteudo) in arquivos)
            {
                using var writer = new StreamWriter(zip.CreateEntry(nome).Open(), Encoding.UTF8);
                writer.Write(conteudo);
            }
        }
        return stream.ToArray();
    }
}
