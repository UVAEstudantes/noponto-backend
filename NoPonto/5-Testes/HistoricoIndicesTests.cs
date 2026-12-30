using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using NoPonto.Domain.Entities;
using Xunit;

namespace NoPonto.Tests;

// HistoricoPassagens: so ficam os indices que pagam a escrita.
// Os compostos de ML/diagnostico tinham 0 scans em producao e os
// simples de FK que a convencao criaria no lugar deles estouraram
// a janela do deploy ao serem criados na tabela de 5 GB.
public sealed class HistoricoIndicesTests
{
    [Fact]
    public void ModeloHistoricoSoTemIndicesQuePagam()
    {
        using var db = new TransporteDbContext(
            new DbContextOptionsBuilder<TransporteDbContext>()
                .UseNpgsql("Host=localhost;Database=not-opened",
                    x => x.UseNetTopologySuite())
                .Options);
        var modelo = db.GetService<IDesignTimeModel>().Model;
        var historico = modelo.FindEntityType(typeof(HistoricoPassagem))!;

        var indices = historico.GetIndexes()
            .Select(i => string.Join("+", i.Properties.Select(p => p.Name)))
            .OrderBy(nome => nome)
            .ToList();

        Assert.Equal(
            [
                "CodigoLinha+TimestampPassagem",
                "OcorrenciaParadaPadraoId",
                "ViagemId+OcorrenciaParadaPadraoId+Volta",
            ],
            indices);
        Assert.Contains(historico.GetIndexes(), i => i.IsUnique);
    }
}
