using NoPonto.Application.GPS;
using Xunit;

namespace NoPonto.Tests;

public sealed class VltItsGpsSourceTests
{
    [Fact]
    public void AgregaValidadoresDescartandoOutlier()
    {
        var now = DateTimeOffset.UtcNow;
        GpsDatarioVehicleDto R(double lat, double lon, string servico = "VLT-Linha 1", string sentido = "ida") => new()
        {
            IdVeiculo = "101", Latitude = lat, Longitude = lon, Servico = servico, Sentido = sentido,
            Datetime = now.AddSeconds(-10).ToString("o"),
        };
        var records = new[]
        {
            R(-22.9000, -43.2000), R(-22.9001, -43.2001), R(-22.8999, -43.1999),
            R(-22.8500, -43.1500, "VLT-Linha 3", "volta"), // outlier longe
        };
        var result = VltItsGpsSource.Aggregate(records, now);
        var vehicle = Assert.Single(result);
        Assert.Equal("VLT-101", vehicle.VehicleId);
        Assert.Equal("VLT-1", vehicle.ServiceCode);
        Assert.Equal("0", vehicle.DirectionId);
        Assert.InRange(vehicle.Latitude, -22.901, -22.899);
    }

    [Fact]
    public void SemConsensoNaoPublica()
    {
        var now = DateTimeOffset.UtcNow;
        var records = new[]
        {
            new GpsDatarioVehicleDto { IdVeiculo = "102", Latitude = -22.9, Longitude = -43.2, Servico = null, Datetime = now.ToString("o") },
        };
        Assert.Empty(VltItsGpsSource.Aggregate(records, now));
    }
}
