using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Regua honesta do shadow do ETA: causa observada das previsoes expiradas e
// histograma da duracao das perdas de identidade recuperadas, nos agregados
// e na serie por hora. Somente colunas novas com padrao zero; os agregados ja
// gravados nao mudam e a API anterior ignora as colunas. A contagem so
// comeca com EtaShadow:ReguaHonesta ligado, desligado por padrao.
[DbContext(typeof(TransporteDbContext))]
[Migration("20261221190000_EtaShadowReguaHonesta")]
public sealed partial class EtaShadowReguaHonesta : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE "EtaShadowAgregados"
            ADD COLUMN "ExpiradasIdentidade" bigint NOT NULL DEFAULT 0,
            ADD COLUMN "ExpiradasSentido" bigint NOT NULL DEFAULT 0,
            ADD COLUMN "ExpiradasTerminal" bigint NOT NULL DEFAULT 0,
            ADD COLUMN "ExpiradasFimServico" bigint NOT NULL DEFAULT 0,
            ADD COLUMN "ExpiradasDesconhecida" bigint NOT NULL DEFAULT 0,
            ADD COLUMN "HistogramaPerdaIdentidade" bigint[] NOT NULL
                DEFAULT ARRAY[0,0,0,0,0,0,0,0,0,0]::bigint[];
        ALTER TABLE "EtaShadowSerieHora"
            ADD COLUMN "ExpiradasIdentidade" bigint NOT NULL DEFAULT 0,
            ADD COLUMN "ExpiradasSentido" bigint NOT NULL DEFAULT 0,
            ADD COLUMN "ExpiradasTerminal" bigint NOT NULL DEFAULT 0,
            ADD COLUMN "ExpiradasFimServico" bigint NOT NULL DEFAULT 0,
            ADD COLUMN "ExpiradasDesconhecida" bigint NOT NULL DEFAULT 0,
            ADD COLUMN "HistogramaPerdaIdentidade" bigint[] NOT NULL
                DEFAULT ARRAY[0,0,0,0,0,0,0,0,0,0]::bigint[];
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE "EtaShadowAgregados"
                DROP COLUMN IF EXISTS "ExpiradasIdentidade",
                DROP COLUMN IF EXISTS "ExpiradasSentido",
                DROP COLUMN IF EXISTS "ExpiradasTerminal",
                DROP COLUMN IF EXISTS "ExpiradasFimServico",
                DROP COLUMN IF EXISTS "ExpiradasDesconhecida",
                DROP COLUMN IF EXISTS "HistogramaPerdaIdentidade";
            ALTER TABLE "EtaShadowSerieHora"
                DROP COLUMN IF EXISTS "ExpiradasIdentidade",
                DROP COLUMN IF EXISTS "ExpiradasSentido",
                DROP COLUMN IF EXISTS "ExpiradasTerminal",
                DROP COLUMN IF EXISTS "ExpiradasFimServico",
                DROP COLUMN IF EXISTS "ExpiradasDesconhecida",
                DROP COLUMN IF EXISTS "HistogramaPerdaIdentidade";
            """);
}
