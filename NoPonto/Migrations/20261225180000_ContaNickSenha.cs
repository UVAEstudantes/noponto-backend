using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Conta opcional com nick e senha, sessao por token opaco e tabelas
// das proximas etapas (codigo de recuperacao, favoritos sincronizados
// e avaliacoes) criadas juntas para nao gerar migration a cada etapa.
// Tudo aditivo: tabela nova, API anterior ignora.
[DbContext(typeof(TransporteDbContext))]
[Migration("20261225180000_ContaNickSenha")]
public sealed partial class ContaNickSenha : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE IF NOT EXISTS "ContasUsuarios" (
            "Id" uuid NOT NULL,
            "Nick" varchar(20) NULL,
            "NickNormalizado" varchar(20) NULL,
            "SenhaHash" varchar(512) NULL,
            "CriadoEm" timestamp with time zone NOT NULL,
            "UltimoAcessoEm" timestamp with time zone NULL,
            "ApagadaEm" timestamp with time zone NULL,
            CONSTRAINT "PK_ContasUsuarios" PRIMARY KEY ("Id")
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_ContasUsuarios_NickNormalizado"
            ON "ContasUsuarios" ("NickNormalizado")
            WHERE "NickNormalizado" IS NOT NULL AND "ApagadaEm" IS NULL;

        CREATE TABLE IF NOT EXISTS "ContasSessoes" (
            "Id" uuid NOT NULL,
            "ContaId" uuid NOT NULL,
            "TokenHash" varchar(64) NOT NULL,
            "InstalacaoId" uuid NULL,
            "CriadoEm" timestamp with time zone NOT NULL,
            "UltimoUsoEm" timestamp with time zone NOT NULL,
            "ExpiraEm" timestamp with time zone NOT NULL,
            "RevogadoEm" timestamp with time zone NULL,
            CONSTRAINT "PK_ContasSessoes" PRIMARY KEY ("Id"),
            CONSTRAINT "FK_ContasSessoes_ContasUsuarios_ContaId"
                FOREIGN KEY ("ContaId") REFERENCES "ContasUsuarios" ("Id")
                ON DELETE CASCADE
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_ContasSessoes_TokenHash"
            ON "ContasSessoes" ("TokenHash");
        CREATE INDEX IF NOT EXISTS "IX_ContasSessoes_ContaId_ExpiraEm"
            ON "ContasSessoes" ("ContaId", "ExpiraEm");

        CREATE TABLE IF NOT EXISTS "NicksReservados" (
            "NickNormalizado" varchar(20) NOT NULL,
            "ReservadoAte" timestamp with time zone NOT NULL,
            "CriadoEm" timestamp with time zone NOT NULL,
            CONSTRAINT "PK_NicksReservados" PRIMARY KEY ("NickNormalizado")
        );
        CREATE INDEX IF NOT EXISTS "IX_NicksReservados_ReservadoAte"
            ON "NicksReservados" ("ReservadoAte");

        CREATE TABLE IF NOT EXISTS "ContasCodigosRecuperacao" (
            "Id" uuid NOT NULL,
            "ContaId" uuid NOT NULL,
            "CodigoHash" varchar(64) NOT NULL,
            "CriadoEm" timestamp with time zone NOT NULL,
            "UsadoEm" timestamp with time zone NULL,
            "RevogadoEm" timestamp with time zone NULL,
            CONSTRAINT "PK_ContasCodigosRecuperacao" PRIMARY KEY ("Id"),
            CONSTRAINT "FK_ContasCodigosRecuperacao_ContasUsuarios_ContaId"
                FOREIGN KEY ("ContaId") REFERENCES "ContasUsuarios" ("Id")
                ON DELETE CASCADE
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_ContasCodigosRecuperacao_CodigoHash"
            ON "ContasCodigosRecuperacao" ("CodigoHash");
        CREATE INDEX IF NOT EXISTS "IX_ContasCodigosRecuperacao_ContaId_CriadoEm"
            ON "ContasCodigosRecuperacao" ("ContaId", "CriadoEm");

        CREATE TABLE IF NOT EXISTS "ContasFavoritos" (
            "Id" uuid NOT NULL,
            "ContaId" uuid NOT NULL,
            "TipoAlvo" varchar(10) NOT NULL,
            "AlvoId" varchar(120) NOT NULL,
            "Modal" varchar(20) NULL,
            "Ordem" integer NOT NULL,
            "Versao" bigint NOT NULL,
            "CriadoEm" timestamp with time zone NOT NULL,
            "AtualizadoEm" timestamp with time zone NOT NULL,
            "ApagadoEm" timestamp with time zone NULL,
            CONSTRAINT "PK_ContasFavoritos" PRIMARY KEY ("Id"),
            CONSTRAINT "CK_ContasFavoritos_TipoAlvo"
                CHECK ("TipoAlvo" IN ('linha','parada')),
            CONSTRAINT "FK_ContasFavoritos_ContasUsuarios_ContaId"
                FOREIGN KEY ("ContaId") REFERENCES "ContasUsuarios" ("Id")
                ON DELETE CASCADE
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_ContasFavoritos_ContaId_AlvoId"
            ON "ContasFavoritos" ("ContaId", "AlvoId");
        CREATE INDEX IF NOT EXISTS "IX_ContasFavoritos_ContaId_Ordem"
            ON "ContasFavoritos" ("ContaId", "Ordem");

        CREATE TABLE IF NOT EXISTS "ContasAvaliacoes" (
            "Id" uuid NOT NULL,
            "ContaId" uuid NOT NULL,
            "TipoAlvo" varchar(10) NOT NULL,
            "AlvoId" varchar(120) NOT NULL,
            "Modal" varchar(20) NULL,
            "Nota" integer NOT NULL,
            "Etiquetas" jsonb NULL,
            "CriadoEm" timestamp with time zone NOT NULL,
            "AtualizadoEm" timestamp with time zone NOT NULL,
            "ApagadoEm" timestamp with time zone NULL,
            CONSTRAINT "PK_ContasAvaliacoes" PRIMARY KEY ("Id"),
            CONSTRAINT "CK_ContasAvaliacoes_TipoAlvo"
                CHECK ("TipoAlvo" IN ('linha','parada')),
            CONSTRAINT "CK_ContasAvaliacoes_Nota"
                CHECK ("Nota" >= 1 AND "Nota" <= 5),
            CONSTRAINT "CK_ContasAvaliacoes_Etiquetas"
                CHECK ("Etiquetas" IS NULL OR jsonb_typeof("Etiquetas") = 'array'),
            CONSTRAINT "FK_ContasAvaliacoes_ContasUsuarios_ContaId"
                FOREIGN KEY ("ContaId") REFERENCES "ContasUsuarios" ("Id")
                ON DELETE CASCADE
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_ContasAvaliacoes_ContaId_AlvoId"
            ON "ContasAvaliacoes" ("ContaId", "AlvoId")
            WHERE "ApagadoEm" IS NULL;
        CREATE INDEX IF NOT EXISTS "IX_ContasAvaliacoes_AlvoId_CriadoEm"
            ON "ContasAvaliacoes" ("AlvoId", "CriadoEm");
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS "ContasAvaliacoes";
            DROP TABLE IF EXISTS "ContasFavoritos";
            DROP TABLE IF EXISTS "ContasCodigosRecuperacao";
            DROP TABLE IF EXISTS "NicksReservados";
            DROP TABLE IF EXISTS "ContasSessoes";
            DROP TABLE IF EXISTS "ContasUsuarios";
            """);
}
