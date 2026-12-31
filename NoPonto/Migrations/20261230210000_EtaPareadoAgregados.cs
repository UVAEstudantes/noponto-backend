using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Comparacao pareada de ETA: mesma previsao, mesma chegada real, metodos
// atual, candidato de trechos e hibrido. So agregado por dia/linha/
// horizonte/tipo de dia/faixa, sem linha por previsao; poda de 90 dias no
// flush do shadow e mesmo teto de disco das tabelas do shadow.
[DbContext(typeof(TransporteDbContext))]
[Migration("20261230210000_EtaPareadoAgregados")]
public sealed partial class EtaPareadoAgregados : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "EtaPareadoAgregados" (
            "Dia" date NOT NULL,
            "CodigoLinha" varchar(16) NOT NULL,
            "Horizonte" varchar(16) NOT NULL,
            "TipoDia" varchar(16) NOT NULL,
            "Faixa" varchar(16) NOT NULL,
            "Capturadas" bigint NOT NULL DEFAULT 0,
            "Comparacoes" bigint NOT NULL DEFAULT 0,
            "SemDesfecho" bigint NOT NULL DEFAULT 0,
            "SomaErroAtual" double precision NOT NULL DEFAULT 0,
            "SomaAbsAtual" double precision NOT NULL DEFAULT 0,
            "Acerto2Atual" bigint NOT NULL DEFAULT 0,
            "Acerto5Atual" bigint NOT NULL DEFAULT 0,
            "VitoriasAtual" bigint NOT NULL DEFAULT 0,
            "SomaErroCandidato" double precision NOT NULL DEFAULT 0,
            "SomaAbsCandidato" double precision NOT NULL DEFAULT 0,
            "Acerto2Candidato" bigint NOT NULL DEFAULT 0,
            "Acerto5Candidato" bigint NOT NULL DEFAULT 0,
            "VitoriasCandidato" bigint NOT NULL DEFAULT 0,
            "SomaErroHibrido" double precision NOT NULL DEFAULT 0,
            "SomaAbsHibrido" double precision NOT NULL DEFAULT 0,
            "Acerto2Hibrido" bigint NOT NULL DEFAULT 0,
            "Acerto5Hibrido" bigint NOT NULL DEFAULT 0,
            "VitoriasHibrido" bigint NOT NULL DEFAULT 0,
            "AtualizadoEmUtc" timestamptz NOT NULL DEFAULT now(),
            CONSTRAINT "PK_EtaPareadoAgregados" PRIMARY KEY (
                "Dia","CodigoLinha","Horizonte","TipoDia","Faixa")
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""DROP TABLE IF EXISTS "EtaPareadoAgregados";""");
}
