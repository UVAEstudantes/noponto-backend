using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// A fusao de fontes em sombra reusa ColetaContinuidadeAgregados com a
// fonte fusao_fontes, mas o CHECK original so aceitava continuidade e
// its_direcionada. Cada flush violava a constraint e a transacao inteira
// voltava, inclusive os agregados das outras fontes. Ampliar a lista e
// aditivo: nenhuma linha existente muda e a API anterior ignora a fonte
// nova na leitura.
[DbContext(typeof(TransporteDbContext))]
[Migration("20270102070000_ColetaAgregadosFusaoFontes")]
public sealed partial class ColetaAgregadosFusaoFontes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE "ColetaContinuidadeAgregados"
                DROP CONSTRAINT IF EXISTS "CK_ColetaContinuidadeAgregados_Fonte";
            ALTER TABLE "ColetaContinuidadeAgregados"
                ADD CONSTRAINT "CK_ColetaContinuidadeAgregados_Fonte" CHECK (
                    "Fonte" IN ('continuidade','its_direcionada','fusao_fontes'));
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DELETE FROM "ColetaContinuidadeAgregados"
            WHERE "Fonte" = 'fusao_fontes';
            ALTER TABLE "ColetaContinuidadeAgregados"
                DROP CONSTRAINT IF EXISTS "CK_ColetaContinuidadeAgregados_Fonte";
            ALTER TABLE "ColetaContinuidadeAgregados"
                ADD CONSTRAINT "CK_ColetaContinuidadeAgregados_Fonte" CHECK (
                    "Fonte" IN ('continuidade','its_direcionada'));
            """);
}
