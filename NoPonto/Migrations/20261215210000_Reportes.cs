using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Tabela de reportes de problema enviados pelos usuarios (fatia 3 de Avisos e Reportes).
public sealed partial class Reportes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "Reportes" (
            "Id" uuid NOT NULL CONSTRAINT "PK_Reportes" PRIMARY KEY,
            "Texto" varchar(1000) NOT NULL,
            "Contato" varchar(200) NULL,
            "VersaoApp" varchar(40) NULL,
            "Plataforma" varchar(40) NULL,
            "Contexto" varchar(500) NULL,
            "Estado" varchar(20) NOT NULL DEFAULT 'novo',
            "CriadoEm" timestamptz NOT NULL,
            CONSTRAINT "CK_Reportes_Estado" CHECK ("Estado" IN ('novo','lido','resolvido'))
        );
        CREATE INDEX "IX_Reportes_Estado_CriadoEm" ON "Reportes" ("Estado", "CriadoEm");
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""DROP TABLE IF EXISTS "Reportes";""");
}
