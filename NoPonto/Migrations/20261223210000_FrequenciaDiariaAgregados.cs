using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Viagens GPS por linha/tipo de dia/hora/data do Rio, somadas do
// mesmo cruzamento do meio do traçado da FrequenciaAgregados. O
// agregado por padrão não guarda data; sem o recorte diário não dá
// para cruzar embarques Jaé com viagens das mesmas datas da janela
// móvel, e índice de períodos diferentes não é índice. Retenção de
// 120 dias podada no flush da frequência; tabela nova e aditiva, a
// API anterior ignora.
[DbContext(typeof(TransporteDbContext))]
[Migration("20261223210000_FrequenciaDiariaAgregados")]
public sealed partial class FrequenciaDiariaAgregados : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "FrequenciaDiariaAgregados" (
            "CodigoLinha" varchar(16) NOT NULL,
            "TipoDia" varchar(16) NOT NULL,
            "Hora" integer NOT NULL,
            "DataRio" date NOT NULL,
            "Passagens" bigint NOT NULL DEFAULT 0,
            CONSTRAINT "PK_FrequenciaDiariaAgregados" PRIMARY KEY (
                "CodigoLinha","TipoDia","Hora","DataRio"),
            CONSTRAINT "CK_FrequenciaDiariaAgregados_Hora" CHECK (
                "Hora" BETWEEN 0 AND 23),
            CONSTRAINT "CK_FrequenciaDiariaAgregados_TipoDia" CHECK (
                "TipoDia" IN ('util','sabado','domingo')),
            CONSTRAINT "CK_FrequenciaDiariaAgregados_Passagens" CHECK (
                "Passagens" >= 0)
        );
        CREATE INDEX "IX_FrequenciaDiariaAgregados_LinhaData"
            ON "FrequenciaDiariaAgregados" (upper("CodigoLinha"),"DataRio");
        CREATE INDEX "IX_FrequenciaDiariaAgregados_DataRio"
            ON "FrequenciaDiariaAgregados" ("DataRio");
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS "FrequenciaDiariaAgregados";
            """);
}
