using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations
{
    /// <inheritdoc />
    public partial class RemoveIndicesNaoUsadosHistoricoPassagens : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Medicao em producao (2026-12-30): heap de 5 GB e 13 GB de
            // indices, stats nunca resetadas. Os 8 compostos abaixo tinham
            // 0 scans e somavam ~9,3 GB; cada passagem inserida pagava a
            // escrita neles. Ficam PK, o unico ViagemId+Ocorrencia+Volta
            // (716 mil scans, trava da passagem), CodigoLinha+Timestamp
            // (adm/ML) e OcorrenciaParadaPadraoId (FK). Os tres simples
            // criados no fim sao os indices de FK (PadraoVersao, Parada,
            // Sentido) que o EF mantem por convencao sem os compostos.
            migrationBuilder.DropIndex(
                name: "IX_HistoricoPassagens_CodigoLinha_PadraoVersaoId_TimestampGps",
                table: "HistoricoPassagens");

            migrationBuilder.DropIndex(
                name: "IX_HistoricoPassagens_Ordem_TimestampGps",
                table: "HistoricoPassagens");

            migrationBuilder.DropIndex(
                name: "IX_HistoricoPassagens_Ordem_TimestampPassagem",
                table: "HistoricoPassagens");

            migrationBuilder.DropIndex(
                name: "IX_HistoricoPassagens_PadraoVersaoId_TimestampPassagem",
                table: "HistoricoPassagens");

            migrationBuilder.DropIndex(
                name: "IX_HistoricoPassagens_ParadaId_TimestampGps",
                table: "HistoricoPassagens");

            migrationBuilder.DropIndex(
                name: "IX_HistoricoPassagens_SentidoId_TimestampPassagem",
                table: "HistoricoPassagens");

            migrationBuilder.DropIndex(
                name: "IX_HistoricoPassagens_TimestampGps",
                table: "HistoricoPassagens");

            migrationBuilder.DropIndex(
                name: "IX_HistoricoPassagens_ViagemId_TimestampPassagem",
                table: "HistoricoPassagens");

            migrationBuilder.CreateIndex(
                name: "IX_HistoricoPassagens_PadraoVersaoId",
                table: "HistoricoPassagens",
                column: "PadraoVersaoId");

            migrationBuilder.CreateIndex(
                name: "IX_HistoricoPassagens_ParadaId",
                table: "HistoricoPassagens",
                column: "ParadaId");

            migrationBuilder.CreateIndex(
                name: "IX_HistoricoPassagens_SentidoId",
                table: "HistoricoPassagens",
                column: "SentidoId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_HistoricoPassagens_PadraoVersaoId",
                table: "HistoricoPassagens");

            migrationBuilder.DropIndex(
                name: "IX_HistoricoPassagens_ParadaId",
                table: "HistoricoPassagens");

            migrationBuilder.DropIndex(
                name: "IX_HistoricoPassagens_SentidoId",
                table: "HistoricoPassagens");

            migrationBuilder.CreateIndex(
                name: "IX_HistoricoPassagens_CodigoLinha_PadraoVersaoId_TimestampGps",
                table: "HistoricoPassagens",
                columns: new[] { "CodigoLinha", "PadraoVersaoId", "TimestampGps" });

            migrationBuilder.CreateIndex(
                name: "IX_HistoricoPassagens_Ordem_TimestampGps",
                table: "HistoricoPassagens",
                columns: new[] { "Ordem", "TimestampGps" });

            migrationBuilder.CreateIndex(
                name: "IX_HistoricoPassagens_Ordem_TimestampPassagem",
                table: "HistoricoPassagens",
                columns: new[] { "Ordem", "TimestampPassagem" });

            migrationBuilder.CreateIndex(
                name: "IX_HistoricoPassagens_PadraoVersaoId_TimestampPassagem",
                table: "HistoricoPassagens",
                columns: new[] { "PadraoVersaoId", "TimestampPassagem" });

            migrationBuilder.CreateIndex(
                name: "IX_HistoricoPassagens_ParadaId_TimestampGps",
                table: "HistoricoPassagens",
                columns: new[] { "ParadaId", "TimestampGps" });

            migrationBuilder.CreateIndex(
                name: "IX_HistoricoPassagens_SentidoId_TimestampPassagem",
                table: "HistoricoPassagens",
                columns: new[] { "SentidoId", "TimestampPassagem" });

            migrationBuilder.CreateIndex(
                name: "IX_HistoricoPassagens_TimestampGps",
                table: "HistoricoPassagens",
                column: "TimestampGps");

            migrationBuilder.CreateIndex(
                name: "IX_HistoricoPassagens_ViagemId_TimestampPassagem",
                table: "HistoricoPassagens",
                columns: new[] { "ViagemId", "TimestampPassagem" });
        }
    }
}
