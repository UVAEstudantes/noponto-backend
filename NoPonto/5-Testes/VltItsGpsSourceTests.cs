using Microsoft.Extensions.Logging.Abstractions;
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

    [Fact]
    public void VelocidadeReportadaDosValidadoresEhUsada()
    {
        var now = DateTimeOffset.UtcNow;
        var records = Enumerable.Range(0, 3).Select(_ => new GpsDatarioVehicleDto
        {
            IdVeiculo = "101", Latitude = -22.9, Longitude = -43.2, Servico = "VLT-Linha 1",
            Sentido = "ida", Velocidade = 22, Datetime = now.AddSeconds(-10).ToString("o"),
        }).ToArray();
        Assert.Equal(22, Assert.Single(VltItsGpsSource.Aggregate(records, now)).SpeedKmh);
    }

    [Fact]
    public void SemVelocidadeReportadaDerivaDoDeslocamentoNaJanela()
    {
        var now = DateTimeOffset.UtcNow;
        GpsDatarioVehicleDto R(double lat, int secondsAgo) => new()
        {
            IdVeiculo = "101", Latitude = lat, Longitude = -43.2, Servico = "VLT-Linha 1",
            Sentido = "ida", Datetime = now.AddSeconds(-secondsAgo).ToString("o"),
        };
        // Cerca de 300 m em 60 s: perto de 18 km/h.
        var records = new[] { R(-22.9000, 90), R(-22.9000, 88), R(-22.9000, 86),
                              R(-22.8973, 30), R(-22.8973, 28), R(-22.8973, 26) };
        var vehicle = Assert.Single(VltItsGpsSource.Aggregate(records, now));
        Assert.InRange(vehicle.SpeedKmh, 14, 22);
    }

    [Fact]
    public void DerivaVelocidadeEntreCiclosERejeitaSalto()
    {
        var now = DateTimeOffset.UtcNow;
        var source = new VltItsGpsSource(
            new GpsDatarioClient(new HttpClient(), NullLogger<GpsDatarioClient>.Instance),
            TimeProvider.System, NullLogger<VltItsGpsSource>.Instance);
        GpsObservation Obs(double lat, DateTimeOffset ts) => new()
        {
            VehicleId = "VLT-101", Latitude = lat, Longitude = -43.2, GpsTimestamp = ts,
            SpeedKmh = 0, ServiceCode = "VLT-1", Source = "VLT_ITS", Provider = "ITS_VLT",
        };
        Assert.Equal(0, Assert.Single(source.ApplyDerivedSpeed([Obs(-22.9000, now.AddSeconds(-60))], now)).SpeedKmh);
        var moving = Assert.Single(source.ApplyDerivedSpeed([Obs(-22.8973, now)], now));
        Assert.InRange(moving.SpeedKmh, 14, 22);
        // Salto de quilômetros em poucos segundos não vira velocidade.
        var jump = Assert.Single(source.ApplyDerivedSpeed([Obs(-22.8500, now.AddSeconds(30))], now.AddSeconds(30)));
        Assert.Equal(0, jump.SpeedKmh);
    }
}
