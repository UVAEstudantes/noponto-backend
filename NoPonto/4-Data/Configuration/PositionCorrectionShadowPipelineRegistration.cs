using Microsoft.Extensions.DependencyInjection;
using NoPonto.Application.GPS;

namespace NoPonto.Data.Configuration;

public static class PositionCorrectionShadowPipelineRegistration
{
    // A tabela PositionCorrectionShadowOrigins (6,3 GB) e dropada na
    // migration 20261230020000_DropPositionCorrectionShadowOrigins, depois do
    // dump arquivado no HD. A persistencia do experimento nao sobe mais:
    // nenhuma flag do ambiente religa publisher/worker/repositorio, para
    // nunca inserir numa tabela que nao existe. Religar a coleta exige novo
    // desenho de armazenamento com retencao e migration propria; o contrato
    // do shadow (factory/codec/metricas) fica para esse redesenho.
    public static IServiceCollection AddPositionCorrectionShadowPipeline(
        this IServiceCollection services, bool shadowEnabled = false,
        bool retentionEnabled = true, bool databasePersistenceEnabled = false,
        bool tableRetentionEnabled = false)
    {
        _ = shadowEnabled;
        _ = retentionEnabled;
        _ = databasePersistenceEnabled;
        _ = tableRetentionEnabled;
        services.AddSingleton<PositionCorrectionShadowMetrics>();
        services.AddSingleton<IPositionCorrectionShadowIngress,
            NoOpPositionCorrectionShadowIngress>();
        return services;
    }
}
