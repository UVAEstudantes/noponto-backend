using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Reporte ganha modelo do aparelho e versao do sistema.
public sealed partial class ReportesAparelho : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "Reportes"
            ADD COLUMN IF NOT EXISTS "ModeloAparelho" varchar(80) NULL,
            ADD COLUMN IF NOT EXISTS "VersaoSistema" varchar(40) NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "Reportes"
            DROP COLUMN IF EXISTS "ModeloAparelho",
            DROP COLUMN IF EXISTS "VersaoSistema";
        """);
}
