using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Reporte ganha instalacao do app e registro da resposta da administracao.
public sealed partial class ReportesInstalacao : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "Reportes"
            ADD COLUMN IF NOT EXISTS "InstalacaoId" uuid NULL,
            ADD COLUMN IF NOT EXISTS "Resposta" varchar(500) NULL,
            ADD COLUMN IF NOT EXISTS "RespondidoEm" timestamptz NULL;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "Reportes"
            DROP COLUMN IF EXISTS "InstalacaoId",
            DROP COLUMN IF EXISTS "Resposta",
            DROP COLUMN IF EXISTS "RespondidoEm";
        """);
}
