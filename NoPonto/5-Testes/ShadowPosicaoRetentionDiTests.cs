using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NoPonto.Application.GPS;
using NoPonto.Data.Configuration;
using Xunit;

namespace NoPonto.Tests;

public sealed class ShadowPosicaoRetentionDiTests
{
    [Fact]
    public void Shadow_ligado_continua_noop_sem_workers()
    {
        // A tabela PositionCorrectionShadowOrigins foi dropada: mesmo com
        // shadow e retencao ligados, nenhum worker sobe e o ingress e NoOp.
        var services = new ServiceCollection();
        services.AddSingleton(new PositionCorrectionShadowPipelineOptions
        {
            RetentionEnabled = true,
            DatabasePersistenceEnabled = true,
            TableRetentionEnabled = true
        });
        services.AddPositionCorrectionShadowPipeline(
            shadowEnabled: true, retentionEnabled: true,
            databasePersistenceEnabled: true, tableRetentionEnabled: true);
        using var provider = services.BuildServiceProvider();
        Assert.IsType<NoOpPositionCorrectionShadowIngress>(
            provider.GetRequiredService<IPositionCorrectionShadowIngress>());
        Assert.Empty(provider.GetServices<IHostedService>());
        Assert.False(provider.GetRequiredService<IPositionCorrectionShadowIngress>()
            .TryOffer(PositionCorrectionShadowInfrastructureTests.Origin()));
    }
}
