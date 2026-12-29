using NoPonto.API.Configuration;
using Xunit;

namespace NoPonto.Tests;

public sealed class DeployMigrationsCommandTests
{
    [Theory]
    [InlineData("CREATE TABLE \"AuditoriaAdminEstrutura\" (\"Id\" uuid NOT NULL);")]
    [InlineData("ALTER TABLE \"Linhas\" ADD \"NovaColuna\" text;")]
    [InlineData("CREATE INDEX \"IX_X\" ON \"Linhas\" (\"Codigo\");")]
    [InlineData("ALTER TABLE \"Linhas\" ADD CONSTRAINT \"CK_X\" CHECK (\"Codigo\" <> '');")]
    [InlineData("ALTER TABLE \"Linhas\" ALTER COLUMN \"Nome\" DROP NOT NULL;")]
    [InlineData("INSERT INTO \"__EFMigrationsHistory\" VALUES ('20261221052839_AuditoriaAdminEstrutura', '9.0.23');")]
    public void ScriptAditivo_NaoBloqueia(string script) =>
        Assert.False(DeployMigrationsCommand.ContemOperacaoDestrutiva(script));

    [Theory]
    [InlineData("DROP TABLE \"Antiga\";")]
    [InlineData("ALTER TABLE \"Linhas\" DROP COLUMN \"Legado\";")]
    [InlineData("ALTER TABLE \"Linhas\" DROP CONSTRAINT \"FK_X\";")]
    [InlineData("ALTER TABLE \"Linhas\" ALTER COLUMN \"Valor\" TYPE numeric(12,2);")]
    [InlineData("ALTER TABLE \"Linhas\" ALTER COLUMN \"Nome\" SET NOT NULL;")]
    [InlineData("ALTER TABLE \"Linhas\" RENAME TO \"LinhasNova\";")]
    [InlineData("ALTER TABLE \"Linhas\" RENAME COLUMN \"Nome\" TO \"Titulo\";")]
    [InlineData("TRUNCATE TABLE \"Historico\";")]
    [InlineData("DELETE FROM \"Historico\" WHERE \"Id\" = 1;")]
    public void ScriptDestrutivo_Bloqueia(string script) =>
        Assert.True(DeployMigrationsCommand.ContemOperacaoDestrutiva(script));

    [Fact]
    public void TextoGravado_NaoDisparaTrava()
    {
        var script = "INSERT INTO \"Avisos\" (\"Texto\") VALUES ('DROP TABLE nao e comando aqui');\n"
            + "-- DROP COLUMN em comentario tambem nao\n"
            + "CREATE TABLE \"Nova\" (\"Id\" uuid NOT NULL);";
        Assert.False(DeployMigrationsCommand.ContemOperacaoDestrutiva(script));
    }

    [Fact]
    public void Liberadas_LeIdsComMotivoEIgnoraComentarios()
    {
        var caminho = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        try
        {
            File.WriteAllText(caminho,
                "# comentario\n\n20260101000000_RemoveLegado # etapa final, rollback no backup\n"
                + "20260202000000_Outra\n");
            var liberadas = DeployMigrationsCommand.LerLiberadas(caminho);
            Assert.Equal(
                new HashSet<string> { "20260101000000_RemoveLegado", "20260202000000_Outra" },
                liberadas);
        }
        finally
        {
            File.Delete(caminho);
        }
    }

    [Fact]
    public void Pendentes_SaoDeclaradasForaDoHistorico()
    {
        var declaradas = new List<string> { "20260101_A", "20260102_B", "20260103_C" };
        Assert.Equal(
            new List<string> { "20260102_B", "20260103_C" },
            DeployMigrationsCommand.CalcularPendentes(
                declaradas, new HashSet<string> { "20260101_A" }));
        Assert.Equal(
            declaradas,
            DeployMigrationsCommand.CalcularPendentes(declaradas, new HashSet<string>()));
        Assert.Empty(DeployMigrationsCommand.CalcularPendentes(
            declaradas, new HashSet<string>(declaradas)));
    }

    [Fact]
    public void IdsDaAssembly_VemOrdenadosSemDuplicar()
    {
        var ids = DeployMigrationsCommand.IdsDeMigrationsDaAssembly();
        Assert.NotEmpty(ids);
        Assert.Equal(ids.OrderBy(id => id, StringComparer.Ordinal), ids);
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void Liberadas_ArquivoAusente_EhVazio() =>
        Assert.Empty(DeployMigrationsCommand.LerLiberadas(
            Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())));
}
