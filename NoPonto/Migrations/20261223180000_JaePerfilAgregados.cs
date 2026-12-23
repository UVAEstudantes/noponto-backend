using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Perfil de embarques Jaé agregado (8 semanas) importado pela rota
// admin: serviço/modo/sentido/tipo de dia/hora, com a janela e a data
// de importação em cada célula. Substituição inteira a cada
// importação, sem histórico bruto e sem dado individual; a API
// anterior ignora a tabela e sem importação o recurso responde 404.
[DbContext(typeof(TransporteDbContext))]
[Migration("20261223180000_JaePerfilAgregados")]
public sealed partial class JaePerfilAgregados : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "JaePerfilAgregados" (
            "Servico" varchar(32) NOT NULL,
            "Modo" varchar(32) NOT NULL,
            "Descricao" varchar(256) NOT NULL DEFAULT '',
            "Sentido" varchar(32) NOT NULL DEFAULT '',
            "TipoDia" varchar(16) NOT NULL,
            "Hora" integer NOT NULL,
            "Passageiros" bigint NOT NULL DEFAULT 0,
            "Dias" integer NOT NULL DEFAULT 0,
            "JanelaInicio" date NOT NULL,
            "JanelaFim" date NOT NULL,
            "ImportadoEmUtc" timestamptz NOT NULL DEFAULT now(),
            CONSTRAINT "PK_JaePerfilAgregados" PRIMARY KEY (
                "Servico","Modo","Sentido","TipoDia","Hora"),
            CONSTRAINT "CK_JaePerfilAgregados_Hora" CHECK ("Hora" BETWEEN 0 AND 23),
            CONSTRAINT "CK_JaePerfilAgregados_TipoDia" CHECK (
                "TipoDia" IN ('util','sabado','domingo','feriado')),
            CONSTRAINT "CK_JaePerfilAgregados_Contagens" CHECK (
                "Passageiros" >= 0 AND "Dias" > 0)
        );
        CREATE INDEX "IX_JaePerfilAgregados_Servico"
            ON "JaePerfilAgregados" (upper("Servico"));
        CREATE INDEX "IX_JaePerfilAgregados_Modo"
            ON "JaePerfilAgregados" (upper("Modo"));
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS "JaePerfilAgregados";
            """);
}
