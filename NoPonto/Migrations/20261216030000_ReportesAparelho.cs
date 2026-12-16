using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Reporte ganha aparelho, sistema e pacote de diagnostico em colunas separadas.
public sealed partial class ReportesAparelho : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "Reportes"
            ADD COLUMN IF NOT EXISTS "ModeloAparelho" varchar(80) NULL,
            ADD COLUMN IF NOT EXISTS "VersaoSistema" varchar(40) NULL,
            ADD COLUMN IF NOT EXISTS "BateriaPercentual" integer NULL,
            ADD COLUMN IF NOT EXISTS "BateriaCarregando" boolean NULL,
            ADD COLUMN IF NOT EXISTS "ModoEconomiaBateria" boolean NULL,
            ADD COLUMN IF NOT EXISTS "TipoRede" varchar(20) NULL,
            ADD COLUMN IF NOT EXISTS "UltimaFuncionalidade" varchar(120) NULL,
            ADD COLUMN IF NOT EXISTS "FluxoLogs" varchar(4000) NULL,
            ADD COLUMN IF NOT EXISTS "PermissaoNotificacao" varchar(30) NULL,
            ADD COLUMN IF NOT EXISTS "Tema" varchar(10) NULL,
            ADD COLUMN IF NOT EXISTS "EscalaFonte" double precision NULL,
            ADD COLUMN IF NOT EXISTS "TamanhoTela" varchar(30) NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "Reportes"
            DROP COLUMN IF EXISTS "ModeloAparelho",
            DROP COLUMN IF EXISTS "VersaoSistema",
            DROP COLUMN IF EXISTS "BateriaPercentual",
            DROP COLUMN IF EXISTS "BateriaCarregando",
            DROP COLUMN IF EXISTS "ModoEconomiaBateria",
            DROP COLUMN IF EXISTS "TipoRede",
            DROP COLUMN IF EXISTS "UltimaFuncionalidade",
            DROP COLUMN IF EXISTS "FluxoLogs",
            DROP COLUMN IF EXISTS "PermissaoNotificacao",
            DROP COLUMN IF EXISTS "Tema",
            DROP COLUMN IF EXISTS "EscalaFonte",
            DROP COLUMN IF EXISTS "TamanhoTela";
        """);
}
