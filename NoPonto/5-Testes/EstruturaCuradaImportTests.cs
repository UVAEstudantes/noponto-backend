using NoPonto.Application.EstruturaCurada;
using Xunit;

namespace NoPonto.Tests;

// Importacao curada de VLT e metro: a tarifa base entra como curadoria
// manual, dentro das fontes que a restricao CK_Tarifas_Fonte aceita.
public sealed class EstruturaCuradaImportTests
{
    [Fact]
    public void FonteDaTarifaCuradaRespeitaRestricaoDoBanco()
    {
        Assert.Contains(EstruturaCuradaImportService.FonteTarifa,
            new[] { "MANUAL", "ARCGIS_SPPO" });
    }
}
