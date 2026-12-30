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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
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
