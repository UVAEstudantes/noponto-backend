using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Frequencia observada por padrao de linha, em sombra: agregado de
// passagens (cruzamento do meio do tracado, uma vez por viagem/volta) e
// intervalos entre veiculos consecutivos, por tipo de dia e hora do Rio,
// com histograma de intervalos para mediana e p25-p75 aproximados. Sem
// GPS bruto e sem tocar em tabela existente; a API anterior ignora a
// tabela. A coleta comeca ligada (Frequencia:Enabled) e para sozinha no
// teto de disco conferido a cada flush.
[DbContext(typeof(TransporteDbContext))]
[Migration("20261222180000_FrequenciaAgregados")]
public sealed partial class FrequenciaAgregados : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "FrequenciaAgregados" (
            "CodigoLinha" varchar(16) NOT NULL,
            "SentidoId" uuid NOT NULL,
            "PadraoVersaoId" uuid NOT NULL,
            "TipoDia" varchar(16) NOT NULL,
            "Hora" integer NOT NULL,
            "Passagens" bigint NOT NULL DEFAULT 0,
            "Intervalos" bigint NOT NULL DEFAULT 0,
            "SomaIntervalosSegundos" double precision NOT NULL DEFAULT 0,
            "HistogramaIntervalos" bigint[] NOT NULL DEFAULT ARRAY[0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0]::bigint[],
            "DiasObservados" integer NOT NULL DEFAULT 0,
            "UltimaDataRio" date NOT NULL DEFAULT CURRENT_DATE,
            "PrimeiraObservacaoEmUtc" timestamptz NOT NULL DEFAULT now(),
            "AtualizadoEmUtc" timestamptz NOT NULL DEFAULT now(),
            CONSTRAINT "PK_FrequenciaAgregados" PRIMARY KEY (
                "CodigoLinha","SentidoId","PadraoVersaoId","TipoDia","Hora"),
            CONSTRAINT "CK_FrequenciaAgregados_Hora" CHECK ("Hora" BETWEEN 0 AND 23),
            CONSTRAINT "CK_FrequenciaAgregados_TipoDia" CHECK (
                "TipoDia" IN ('util','sabado','domingo')),
            CONSTRAINT "CK_FrequenciaAgregados_Contagens" CHECK (
                "Passagens" >= 0 AND "Intervalos" >= 0
                AND "SomaIntervalosSegundos" >= 0 AND "DiasObservados" >= 0)
        );
        CREATE INDEX "IX_FrequenciaAgregados_PadraoVersaoId"
            ON "FrequenciaAgregados" ("PadraoVersaoId");
        CREATE INDEX "IX_FrequenciaAgregados_CodigoLinha"
            ON "FrequenciaAgregados" (upper("CodigoLinha"));
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS "FrequenciaAgregados";
            """);
}
