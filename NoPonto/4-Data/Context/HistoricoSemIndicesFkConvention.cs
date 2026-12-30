using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using NoPonto.Domain.Entities;

namespace NoPonto.Data.Context;

// Convencao de indice de FK do EF, com uma excecao escopada: sem os
// indices compostos removidos em 2026-12-30, ela criaria indices
// simples em PadraoVersaoId, ParadaId e SentidoId no
// HistoricoPassagens. Cria-los na tabela de 5 GB estourou a janela
// do deploy segurando lock contra a API, e eles nao pagam: pai
// deleta raramente e um seq scan ocasional e aceitavel. Fora esses
// tres, nesta entidade, o comportamento e o da convencao original.
// O indice simples de OcorrenciaParadaPadraoId, que ja existia, fica.
public sealed class HistoricoSemIndicesFkConvention(
    ProviderConventionSetBuilderDependencies dependencies)
    : ForeignKeyIndexConvention(dependencies)
{
    protected override IConventionIndex? CreateIndex(
        IReadOnlyList<IConventionProperty> properties,
        bool unique,
        IConventionEntityTypeBuilder entityTypeBuilder)
    {
        if (entityTypeBuilder.Metadata.ClrType == typeof(HistoricoPassagem)
            && properties.Count == 1
            && properties[0].Name is nameof(HistoricoPassagem.PadraoVersaoId)
                or nameof(HistoricoPassagem.ParadaId)
                or nameof(HistoricoPassagem.SentidoId))
        {
            return null;
        }

        return base.CreateIndex(properties, unique, entityTypeBuilder);
    }
}
