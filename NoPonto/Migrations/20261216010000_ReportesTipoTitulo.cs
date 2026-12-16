using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Reporte ganha Tipo e Titulo e perde Contato (dado sensivel).
public sealed partial class ReportesTipoTitulo : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "Reportes"
            ADD COLUMN IF NOT EXISTS "Tipo" varchar(20) NOT NULL DEFAULT 'problema',
            ADD COLUMN IF NOT EXISTS "Titulo" varchar(120) NOT NULL DEFAULT '';
        ALTER TABLE "Reportes" ALTER COLUMN "Titulo" DROP DEFAULT;
        ALTER TABLE "Reportes" DROP COLUMN IF EXISTS "Contato";
        DO $$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM pg_constraint WHERE conname = 'CK_Reportes_Tipo'
            ) THEN
                ALTER TABLE "Reportes"
                    ADD CONSTRAINT "CK_Reportes_Tipo"
                    CHECK ("Tipo" IN ('problema','sugestao','outro'));
            END IF;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "Reportes" DROP CONSTRAINT IF EXISTS "CK_Reportes_Tipo";
        ALTER TABLE "Reportes"
            DROP COLUMN IF EXISTS "Tipo",
            DROP COLUMN IF EXISTS "Titulo",
            ADD COLUMN IF NOT EXISTS "Contato" varchar(200) NULL;
        """);
}
