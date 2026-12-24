using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations;

// Agregados da coleta de continuidade (memoria do veiculo) e da ITS
// direcionada em sombra: os contadores viviam so no processo e sumiam a
// cada restart. Uma linha por hora e fonte, contadores/medidores em
// jsonb de bigint, flush de 1 minuto somando o delta no balde da hora e
// retencao de 90 dias podada no flush (maximo de 4.320 linhas). Nenhuma
// linha por evento, veiculo ou posicao. Tabela nova e aditiva, fora do
// modelo do EF como FrequenciaAgregados; a API anterior ignora.
[DbContext(typeof(TransporteDbContext))]
[Migration("20261224013000_ColetaContinuidadeAgregados")]
public sealed partial class ColetaContinuidadeAgregados : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "ColetaContinuidadeAgregados" (
            "HoraUtc" timestamp with time zone NOT NULL,
            "Fonte" varchar(32) NOT NULL,
            "Contadores" jsonb NOT NULL DEFAULT '{}'::jsonb,
            "Medidores" jsonb NOT NULL DEFAULT '{}'::jsonb,
            "AtualizadoEmUtc" timestamp with time zone NOT NULL DEFAULT now(),
            CONSTRAINT "PK_ColetaContinuidadeAgregados" PRIMARY KEY (
                "HoraUtc","Fonte"),
            CONSTRAINT "CK_ColetaContinuidadeAgregados_Fonte" CHECK (
                "Fonte" IN ('continuidade','its_direcionada')),
            CONSTRAINT "CK_ColetaContinuidadeAgregados_Contadores" CHECK (
                jsonb_typeof("Contadores") = 'object'),
            CONSTRAINT "CK_ColetaContinuidadeAgregados_Medidores" CHECK (
                jsonb_typeof("Medidores") = 'object')
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS "ColetaContinuidadeAgregados";
            """);
}
