using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NoPonto.Application.GPS;
using Xunit;

namespace NoPonto.Tests;

public sealed partial class ItsCurrentGpsSourceTests
{
    [Fact]
    public async Task ShadowsDoNotImplicitlyEnableOperationalFallback()
    {
        var primary = new PrimaryStub(); var fallback = new SnapshotSupportStub();
        var resolver = new GpsSourceResolver([primary, fallback], Options.Create(new GpsSourcesOptions
        { BusPrimarySource = GpsSourceNames.ItsCurrent, BusShadowSources = [GpsSourceNames.GtfsRealtimeBus] }));
        var selected = Assert.IsAssignableFrom<IStatusGpsSource>(resolver.GetPrimary("BUS"));
        Assert.Equal(StatusFonteGps.Falha, (await selected.GetResultAsync(default)).Status);
        Assert.Equal(0, fallback.Calls); Assert.Same(fallback, Assert.Single(resolver.GetShadows("BUS")));
    }

    [Fact]
    public async Task RecoveryAlsoAcceptsTwoProvenEmptyProbesWithoutPublishing()
    {
        var primary = new PrimaryStub();
        var fallback = new SnapshotSupportStub
        { Read = _ => Task.FromResult(new GpsSourceReadResult(StatusFonteGps.Sucesso, [Observation(GpsSourceNames.GtfsRealtimeBus)], TimeSpan.Zero)) };
        var clock = new Clock();
        var source = (IStatusGpsSource)SupportResolver(primary, fallback, clock).GetPrimary("BUS");
        await source.GetResultAsync(default);
        primary.Read = _ => Task.FromResult(new GpsSourceReadResult(StatusFonteGps.Vazio, [], TimeSpan.Zero));
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(StatusFonteGps.Sucesso, (await source.GetResultAsync(default)).Status);
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(StatusFonteGps.Vazio, (await source.GetResultAsync(default)).Status);
        Assert.Equal(2, fallback.Calls);
    }

    [Theory]
    [InlineData("DATARIO")] [InlineData("ITS_CURRENT")] [InlineData("UNREGISTERED")]
    public void ResolverRejectsUnsupportedFallback(string name)
    {
        var options = new GpsSourcesOptions { BusPrimarySource = GpsSourceNames.ItsCurrent, BusFallbackSource = name };
        IGpsSource[] sources = name == GpsSourceNames.ItsCurrent
            ? [new PrimaryStub(), new SnapshotSupportStub()]
            : [new PrimaryStub(), new SnapshotSupportStub(), new NamedStub(name)];
        Assert.Throws<InvalidOperationException>(() => new GpsSourceResolver(sources, Options.Create(options)));
    }

    [Fact]
    public async Task FallbackDeduplicatesByPhysicalTimestamp()
    {
        var latest = Observation(GpsSourceNames.GtfsRealtimeBus);
        var fallback = new SnapshotSupportStub { Read = _ => Task.FromResult(new GpsSourceReadResult(StatusFonteGps.Sucesso,
            [latest with { GpsTimestamp = latest.GpsTimestamp.AddSeconds(-10), Latitude = -23 }, latest], TimeSpan.Zero, SourceWatermark: Now)) };
        var source = (IStatusGpsSource)SupportResolver(new PrimaryStub(), fallback, new Clock()).GetPrimary("BUS");
        var result = await source.GetResultAsync(default);
        Assert.Equal(latest, Assert.Single(result.Observations)); Assert.Null(result.SourceWatermark);
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task PendingReadinessCannotEscapeGlobalPageLimitOrAcquisitionBudget(bool budget)
    {
        var clock = new Clock(); var calls = 0;
        using var http = new HttpClient(new Handler((_, _) => { calls++; return Task.FromResult(Page(Now.AddSeconds(-30), [], providerState: "pending")); }))
        { BaseAddress = new("https://fixture.invalid/"), Timeout = Timeout.InfiniteTimeSpan };
        var options = new ItsCurrentOptions { RecentUtcWindows = 1, MaxPages = budget ? 60 : 1, AcquisitionBudgetSeconds = budget ? 1 : 90 };
        var source = new ItsCurrentGpsSource(new(http, NullLogger<GpsDatarioClient>.Instance), Options.Create(options), clock, NullLogger<ItsCurrentGpsSource>.Instance);
        var read = source.ReadAsync(default); clock.Advance(TimeSpan.FromSeconds(2));
        var result = await read.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(StatusFonteGps.Parcial, result.Status); Assert.Empty(result.Observations); Assert.Equal(1, calls);
        Assert.Equal(budget ? "acquisition_budget" : "acquisition_limit", result.FailureReason);
    }

    private static GpsObservation Observation(string source) => new()
    {
        VehicleId = "A1", OriginalVehicleId = " a1 ", ServiceCode = "006", Source = source,
        Provider = source == GpsSourceNames.ItsCurrent ? "CONECTA" : "ZIRIX", Modal = "ONIBUS",
        GpsTimestamp = Now.AddSeconds(-5), Latitude = -22.9, Longitude = -43.2,
    };

    private sealed class PrimaryStub : ISnapshotGpsSource
    {
        public int Calls;
        public string Name => GpsSourceNames.ItsCurrent;
        public Func<CancellationToken, Task<GpsSourceReadResult>> Read = _ => Task.FromResult(new GpsSourceReadResult(StatusFonteGps.Falha, [], TimeSpan.Zero));
        public async Task<IReadOnlyList<GpsObservation>> GetPositionsAsync(CancellationToken ct) => (await GetResultAsync(ct)).Observations;
        public Task<GpsSourceReadResult> GetResultAsync(CancellationToken ct) { Calls++; return Read(ct); }
    }

    private sealed class NamedStub(string name) : IGpsSource
    {
        public string Name => name;
        public Task<IReadOnlyList<GpsObservation>> GetPositionsAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyList<GpsObservation>>([]);
    }
}
