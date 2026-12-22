using Microsoft.EntityFrameworkCore;
using NoPonto.Application.EstruturaCurada;
using NoPonto.Domain.Entities;
using Xunit;

namespace NoPonto.Tests;

// Importacao curada de VLT e metro: a tarifa base entra como curadoria
// manual, dentro das fontes que a restricao do banco aceita.
public sealed class EstruturaCuradaImportTests
{
    [Fact]
    public void FonteDaTarifaCuradaRespeitaRestricaoDoBanco()
    {
        var options = new DbContextOptionsBuilder<TransporteDbContext>()
            .UseNpgsql("Host=localhost;Database=not-opened", x => x.UseNetTopologySuite()).Options;
        using var db = new TransporteDbContext(options);
        var restricao = db.Model.FindEntityType(typeof(Tarifa))!
            .GetCheckConstraints().Single(x => x.Name == "CK_Tarifas_Fonte").Sql;

        Assert.Contains($"'{EstruturaCuradaImportService.FonteTarifa}'", restricao);
    }
}
