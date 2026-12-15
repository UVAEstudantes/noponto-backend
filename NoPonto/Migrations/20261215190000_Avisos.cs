using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Tabela de avisos criados pela administracao (fatia 2a de Avisos e Reportes).
public sealed partial class Avisos : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "Avisos" (
            "Id" uuid NOT NULL CONSTRAINT "PK_Avisos" PRIMARY KEY,
            "Tipo" varchar(40) NOT NULL,
            "Titulo" varchar(120) NOT NULL,
            "Mensagem" varchar(500) NOT NULL,
            "Url" varchar(500) NULL,
            "Nivel" varchar(20) NOT NULL DEFAULT 'informativo',
            "Inicio" timestamptz NULL,
            "Fim" timestamptz NULL,
            "CriadoEm" timestamptz NOT NULL,
            CONSTRAINT "CK_Avisos_Nivel" CHECK ("Nivel" IN ('informativo','importante','obrigatorio'))
        );
        CREATE INDEX "IX_Avisos_Inicio_Fim" ON "Avisos" ("Inicio", "Fim");
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""DROP TABLE IF EXISTS "Avisos";""");
}
