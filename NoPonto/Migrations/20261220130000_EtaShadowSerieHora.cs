using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Serie temporal do shadow do ETA: balde de uma hora no horario do Rio
// (gravado em UTC), por linha e horizonte, com histograma do erro absoluto
// em 12 bins para p90 aproximado. Retencao podada no flush.
[DbContext(typeof(TransporteDbContext))]
[Migration("20261220130000_EtaShadowSerieHora")]
public sealed partial class EtaShadowSerieHora : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "EtaShadowSerieHora" (
            "HoraInicioUtc" timestamptz NOT NULL,
            "CodigoLinha" varchar(20) NOT NULL,
            "Horizonte" varchar(16) NOT NULL,
            "Capturadas" bigint NOT NULL DEFAULT 0,
            "SemPrevisao" bigint NOT NULL DEFAULT 0,
            "Fechadas" bigint NOT NULL DEFAULT 0,
            "SemDesfecho" bigint NOT NULL DEFAULT 0,
            "SomaErroSegundos" double precision NOT NULL DEFAULT 0,
            "SomaErroAbsolutoSegundos" double precision NOT NULL DEFAULT 0,
            "Acerto2Min" bigint NOT NULL DEFAULT 0,
            "Acerto5Min" bigint NOT NULL DEFAULT 0,
            "SaltosAcima5Min" bigint NOT NULL DEFAULT 0,
            "ComparacoesSalto" bigint NOT NULL DEFAULT 0,
            "AtualizacoesSemSentido" bigint NOT NULL DEFAULT 0,
            "PerdasIdentidade" bigint NOT NULL DEFAULT 0,
            "SegundosInvisivel" double precision NOT NULL DEFAULT 0,
            "HistogramaErroAbsoluto" bigint[] NOT NULL DEFAULT ARRAY[0,0,0,0,0,0,0,0,0,0,0,0]::bigint[],
            "AtualizadoEmUtc" timestamptz NOT NULL DEFAULT now(),
            CONSTRAINT "PK_EtaShadowSerieHora"
                PRIMARY KEY ("HoraInicioUtc", "CodigoLinha", "Horizonte")
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""DROP TABLE IF EXISTS "EtaShadowSerieHora";""");
}
