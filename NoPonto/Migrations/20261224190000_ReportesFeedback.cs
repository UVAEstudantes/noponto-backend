using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Reporte guiado e conversa: categoria/quando/frequencia/impacto/nota,
// hora da ocorrencia, contexto estruturado e diagnostico versionado em
// jsonb, triagem (prioridade/tags/nota interna) e as tabelas de
// mensagens, "tambem aconteceu" e historico. Tudo aditivo: coluna nova
// anulavel ou com padrao, tabela nova; a API anterior ignora e o app
// antigo continua enviando o mesmo payload.
[DbContext(typeof(TransporteDbContext))]
[Migration("20261224190000_ReportesFeedback")]
public sealed partial class ReportesFeedback : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "Reportes"
            ADD COLUMN IF NOT EXISTS "Categoria" varchar(40) NULL,
            ADD COLUMN IF NOT EXISTS "Quando" varchar(20) NULL,
            ADD COLUMN IF NOT EXISTS "Frequencia" varchar(20) NULL,
            ADD COLUMN IF NOT EXISTS "Impacto" varchar(20) NULL,
            ADD COLUMN IF NOT EXISTS "Nota" integer NULL,
            ADD COLUMN IF NOT EXISTS "OcorridoEm" timestamp with time zone NULL,
            ADD COLUMN IF NOT EXISTS "ContextoEstruturado" jsonb NULL,
            ADD COLUMN IF NOT EXISTS "ModalContexto" varchar(20) NULL,
            ADD COLUMN IF NOT EXISTS "LinhaCodigoContexto" varchar(20) NULL,
            ADD COLUMN IF NOT EXISTS "Diagnostico" jsonb NULL,
            ADD COLUMN IF NOT EXISTS "Prioridade" varchar(10) NOT NULL DEFAULT 'media',
            ADD COLUMN IF NOT EXISTS "Tags" jsonb NULL,
            ADD COLUMN IF NOT EXISTS "NotaInterna" varchar(1000) NULL;

        ALTER TABLE "Reportes" DROP CONSTRAINT IF EXISTS "CK_Reportes_Tipo";
        ALTER TABLE "Reportes" ADD CONSTRAINT "CK_Reportes_Tipo"
            CHECK ("Tipo" IN ('problema','sugestao','pergunta','linha_faltando','outro'));
        ALTER TABLE "Reportes" DROP CONSTRAINT IF EXISTS "CK_Reportes_Categoria";
        ALTER TABLE "Reportes" ADD CONSTRAINT "CK_Reportes_Categoria"
            CHECK ("Categoria" IS NULL OR "Categoria" IN ('horario_eta','veiculo_nao_passou','parada_linha_errada','tarifa_pagamento','radar_notificacao','mapa','travou_fechou','linha_faltando','parada_faltando','informacao_errada','duvida_uso','melhoria','nova_funcao','outro'));
        ALTER TABLE "Reportes" DROP CONSTRAINT IF EXISTS "CK_Reportes_Quando";
        ALTER TABLE "Reportes" ADD CONSTRAINT "CK_Reportes_Quando"
            CHECK ("Quando" IS NULL OR "Quando" IN ('agora','hoje','outro_dia'));
        ALTER TABLE "Reportes" DROP CONSTRAINT IF EXISTS "CK_Reportes_Frequencia";
        ALTER TABLE "Reportes" ADD CONSTRAINT "CK_Reportes_Frequencia"
            CHECK ("Frequencia" IS NULL OR "Frequencia" IN ('uma_vez','as_vezes','sempre'));
        ALTER TABLE "Reportes" DROP CONSTRAINT IF EXISTS "CK_Reportes_Impacto";
        ALTER TABLE "Reportes" ADD CONSTRAINT "CK_Reportes_Impacto"
            CHECK ("Impacto" IS NULL OR "Impacto" IN ('impede','atrapalha','detalhe'));
        ALTER TABLE "Reportes" DROP CONSTRAINT IF EXISTS "CK_Reportes_Nota";
        ALTER TABLE "Reportes" ADD CONSTRAINT "CK_Reportes_Nota"
            CHECK ("Nota" IS NULL OR ("Nota" >= 1 AND "Nota" <= 5));
        ALTER TABLE "Reportes" DROP CONSTRAINT IF EXISTS "CK_Reportes_Prioridade";
        ALTER TABLE "Reportes" ADD CONSTRAINT "CK_Reportes_Prioridade"
            CHECK ("Prioridade" IN ('baixa','media','alta'));
        ALTER TABLE "Reportes" DROP CONSTRAINT IF EXISTS "CK_Reportes_Diagnostico";
        ALTER TABLE "Reportes" ADD CONSTRAINT "CK_Reportes_Diagnostico"
            CHECK ("Diagnostico" IS NULL OR jsonb_typeof("Diagnostico") = 'object');
        ALTER TABLE "Reportes" DROP CONSTRAINT IF EXISTS "CK_Reportes_ContextoEstruturado";
        ALTER TABLE "Reportes" ADD CONSTRAINT "CK_Reportes_ContextoEstruturado"
            CHECK ("ContextoEstruturado" IS NULL OR jsonb_typeof("ContextoEstruturado") = 'object');
        ALTER TABLE "Reportes" DROP CONSTRAINT IF EXISTS "CK_Reportes_Tags";
        ALTER TABLE "Reportes" ADD CONSTRAINT "CK_Reportes_Tags"
            CHECK ("Tags" IS NULL OR jsonb_typeof("Tags") = 'array');

        CREATE INDEX IF NOT EXISTS "IX_Reportes_InstalacaoId_CriadoEm"
            ON "Reportes" ("InstalacaoId", "CriadoEm");
        CREATE INDEX IF NOT EXISTS "IX_Reportes_Categoria_CriadoEm"
            ON "Reportes" ("Categoria", "CriadoEm");
        CREATE INDEX IF NOT EXISTS "IX_Reportes_Prioridade_Estado_CriadoEm"
            ON "Reportes" ("Prioridade", "Estado", "CriadoEm");

        CREATE TABLE IF NOT EXISTS "ReporteMensagens" (
            "Id" uuid NOT NULL,
            "ReporteId" uuid NOT NULL,
            "Autor" varchar(10) NOT NULL,
            "Texto" varchar(1000) NOT NULL,
            "ChaveIdempotencia" uuid NULL,
            "CriadoEm" timestamp with time zone NOT NULL,
            CONSTRAINT "PK_ReporteMensagens" PRIMARY KEY ("Id"),
            CONSTRAINT "CK_ReporteMensagens_Autor"
                CHECK ("Autor" IN ('usuario','equipe')),
            CONSTRAINT "FK_ReporteMensagens_Reportes_ReporteId"
                FOREIGN KEY ("ReporteId") REFERENCES "Reportes" ("Id")
                ON DELETE CASCADE
        );
        CREATE INDEX IF NOT EXISTS "IX_ReporteMensagens_ReporteId_CriadoEm"
            ON "ReporteMensagens" ("ReporteId", "CriadoEm");
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_ReporteMensagens_ReporteId_ChaveIdempotencia"
            ON "ReporteMensagens" ("ReporteId", "ChaveIdempotencia");

        CREATE TABLE IF NOT EXISTS "ReporteTambemAconteceu" (
            "ReporteId" uuid NOT NULL,
            "InstalacaoId" uuid NOT NULL,
            "CriadoEm" timestamp with time zone NOT NULL,
            CONSTRAINT "PK_ReporteTambemAconteceu"
                PRIMARY KEY ("ReporteId", "InstalacaoId"),
            CONSTRAINT "FK_ReporteTambemAconteceu_Reportes_ReporteId"
                FOREIGN KEY ("ReporteId") REFERENCES "Reportes" ("Id")
                ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS "ReporteHistorico" (
            "Id" uuid NOT NULL,
            "ReporteId" uuid NOT NULL,
            "TipoEvento" varchar(20) NOT NULL,
            "Detalhe" varchar(500) NULL,
            "CriadoEm" timestamp with time zone NOT NULL,
            CONSTRAINT "PK_ReporteHistorico" PRIMARY KEY ("Id"),
            CONSTRAINT "CK_ReporteHistorico_TipoEvento"
                CHECK ("TipoEvento" IN ('criacao','estado','resposta','triagem','complemento')),
            CONSTRAINT "FK_ReporteHistorico_Reportes_ReporteId"
                FOREIGN KEY ("ReporteId") REFERENCES "Reportes" ("Id")
                ON DELETE CASCADE
        );
        CREATE INDEX IF NOT EXISTS "IX_ReporteHistorico_ReporteId_CriadoEm"
            ON "ReporteHistorico" ("ReporteId", "CriadoEm");
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS "ReporteHistorico";
            DROP TABLE IF EXISTS "ReporteTambemAconteceu";
            DROP TABLE IF EXISTS "ReporteMensagens";
            DROP INDEX IF EXISTS "IX_Reportes_Prioridade_Estado_CriadoEm";
            DROP INDEX IF EXISTS "IX_Reportes_Categoria_CriadoEm";
            DROP INDEX IF EXISTS "IX_Reportes_InstalacaoId_CriadoEm";
            ALTER TABLE "Reportes"
                DROP CONSTRAINT IF EXISTS "CK_Reportes_Tags",
                DROP CONSTRAINT IF EXISTS "CK_Reportes_ContextoEstruturado",
                DROP CONSTRAINT IF EXISTS "CK_Reportes_Diagnostico",
                DROP CONSTRAINT IF EXISTS "CK_Reportes_Prioridade",
                DROP CONSTRAINT IF EXISTS "CK_Reportes_Nota",
                DROP CONSTRAINT IF EXISTS "CK_Reportes_Impacto",
                DROP CONSTRAINT IF EXISTS "CK_Reportes_Frequencia",
                DROP CONSTRAINT IF EXISTS "CK_Reportes_Quando",
                DROP CONSTRAINT IF EXISTS "CK_Reportes_Categoria";
            ALTER TABLE "Reportes" DROP CONSTRAINT IF EXISTS "CK_Reportes_Tipo";
            ALTER TABLE "Reportes" ADD CONSTRAINT "CK_Reportes_Tipo"
                CHECK ("Tipo" IN ('problema','sugestao','outro'));
            ALTER TABLE "Reportes"
                DROP COLUMN IF EXISTS "NotaInterna",
                DROP COLUMN IF EXISTS "Tags",
                DROP COLUMN IF EXISTS "Prioridade",
                DROP COLUMN IF EXISTS "Diagnostico",
                DROP COLUMN IF EXISTS "LinhaCodigoContexto",
                DROP COLUMN IF EXISTS "ModalContexto",
                DROP COLUMN IF EXISTS "ContextoEstruturado",
                DROP COLUMN IF EXISTS "OcorridoEm",
                DROP COLUMN IF EXISTS "Nota",
                DROP COLUMN IF EXISTS "Impacto",
                DROP COLUMN IF EXISTS "Frequencia",
                DROP COLUMN IF EXISTS "Quando",
                DROP COLUMN IF EXISTS "Categoria";
            """);
}
