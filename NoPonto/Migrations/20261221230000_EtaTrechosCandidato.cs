using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Captura agregada de tempo de trecho entre paradas consecutivas e serie
// por dia do candidato de ETA em sombra. Tabelas novas, sem tocar nos
// agregados existentes; a API anterior ignora as tabelas. A contagem so
// comeca com EtaShadow:CapturaTrechos ou EtaShadow:CandidatoTrechos
// ligados, desligados por padrao.
[DbContext(typeof(TransporteDbContext))]
[Migration("20261221230000_EtaTrechosCandidato")]
public sealed partial class EtaTrechosCandidato : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "EtaTrechosAgregados" (
            "CodigoLinha" varchar(16) NOT NULL,
            "SentidoId" uuid NOT NULL,
            "PadraoVersaoId" uuid NOT NULL,
            "OcorrenciaOrigemId" uuid NOT NULL,
            "OcorrenciaDestinoId" uuid NOT NULL,
            "TipoDia" varchar(16) NOT NULL,
            "Faixa" varchar(16) NOT NULL,
            "Contagem" bigint NOT NULL DEFAULT 0,
            "SomaSegundos" double precision NOT NULL DEFAULT 0,
            "SomaQuadradosSegundos" double precision NOT NULL DEFAULT 0,
            "AtualizadoEmUtc" timestamptz NOT NULL DEFAULT now(),
            CONSTRAINT "PK_EtaTrechosAgregados" PRIMARY KEY (
                "CodigoLinha","SentidoId","PadraoVersaoId","OcorrenciaOrigemId",
                "OcorrenciaDestinoId","TipoDia","Faixa")
        );
        CREATE TABLE "EtaCandidatoSerieDia" (
            "Dia" date NOT NULL,
            "Metodo" varchar(32) NOT NULL,
            "CodigoLinha" varchar(16) NOT NULL,
            "Horizonte" varchar(16) NOT NULL,
            "Capturadas" bigint NOT NULL DEFAULT 0,
            "Fechadas" bigint NOT NULL DEFAULT 0,
            "SemDesfecho" bigint NOT NULL DEFAULT 0,
            "SomaErroSegundos" double precision NOT NULL DEFAULT 0,
            "SomaErroAbsolutoSegundos" double precision NOT NULL DEFAULT 0,
            "Acerto2Min" bigint NOT NULL DEFAULT 0,
            "Acerto5Min" bigint NOT NULL DEFAULT 0,
            "ComTabela" bigint NOT NULL DEFAULT 0,
            "Fallback" bigint NOT NULL DEFAULT 0,
            "AtualizadoEmUtc" timestamptz NOT NULL DEFAULT now(),
            CONSTRAINT "PK_EtaCandidatoSerieDia" PRIMARY KEY (
                "Dia","Metodo","CodigoLinha","Horizonte")
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS "EtaCandidatoSerieDia";
            DROP TABLE IF EXISTS "EtaTrechosAgregados";
            """);
}
