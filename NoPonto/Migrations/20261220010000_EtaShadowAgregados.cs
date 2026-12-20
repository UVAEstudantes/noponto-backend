using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Agregados do shadow do ETA atual. Uma linha por celula, sem previsao bruta.
public sealed partial class EtaShadowAgregados : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "EtaShadowAgregados" (
            "Metodo" varchar(20) NOT NULL,
            "CodigoLinha" varchar(20) NOT NULL,
            "Horizonte" varchar(16) NOT NULL,
            "TipoDia" varchar(16) NOT NULL,
            "Faixa" varchar(16) NOT NULL,
            "Capturadas" bigint NOT NULL DEFAULT 0,
            "SemPrevisao" bigint NOT NULL DEFAULT 0,
            "Fechadas" bigint NOT NULL DEFAULT 0,
            "SemDesfecho" bigint NOT NULL DEFAULT 0,
            "SomaErroSegundos" double precision NOT NULL DEFAULT 0,
            "SomaErroAbsolutoSegundos" double precision NOT NULL DEFAULT 0,
            "SomaQuadradosErro" double precision NOT NULL DEFAULT 0,
            "Acerto1Min" bigint NOT NULL DEFAULT 0,
            "Acerto2Min" bigint NOT NULL DEFAULT 0,
            "Acerto5Min" bigint NOT NULL DEFAULT 0,
            "DentroIntervaloIncerteza" bigint NOT NULL DEFAULT 0,
            "SaltosAcima3Min" bigint NOT NULL DEFAULT 0,
            "SaltosAcima5Min" bigint NOT NULL DEFAULT 0,
            "ComparacoesSalto" bigint NOT NULL DEFAULT 0,
            "AtualizacoesSemSentido" bigint NOT NULL DEFAULT 0,
            "PerdasIdentidade" bigint NOT NULL DEFAULT 0,
            "SegundosInvisivel" double precision NOT NULL DEFAULT 0,
            "AtualizadoEmUtc" timestamptz NOT NULL DEFAULT now(),
            CONSTRAINT "PK_EtaShadowAgregados"
                PRIMARY KEY ("Metodo", "CodigoLinha", "Horizonte", "TipoDia", "Faixa")
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""DROP TABLE IF EXISTS "EtaShadowAgregados";""");
}
