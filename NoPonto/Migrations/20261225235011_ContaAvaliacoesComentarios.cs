using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations
{
    /// <inheritdoc />
    public partial class ContaAvaliacoesComentarios : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ContasAvaliacoes_AlvoId_CriadoEm",
                table: "ContasAvaliacoes");

            migrationBuilder.DropIndex(
                name: "IX_ContasAvaliacoes_ContaId_AlvoId",
                table: "ContasAvaliacoes");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AvaliacoesBloqueadasEm",
                table: "ContasUsuarios",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Comentario",
                table: "ContasAvaliacoes",
                type: "character varying(280)",
                maxLength: 280,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "OcultaEm",
                table: "ContasAvaliacoes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ContasAvaliacoes_ContaId_TipoAlvo_AlvoId",
                table: "ContasAvaliacoes",
                columns: new[] { "ContaId", "TipoAlvo", "AlvoId" },
                unique: true,
                filter: "\"ApagadoEm\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ContasAvaliacoes_TipoAlvo_AlvoId_AtualizadoEm",
                table: "ContasAvaliacoes",
                columns: new[] { "TipoAlvo", "AlvoId", "AtualizadoEm" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_ContasAvaliacoes_Comentario",
                table: "ContasAvaliacoes",
                sql: "\"Comentario\" IS NULL OR char_length(\"Comentario\") <= 280");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ContasAvaliacoes_ContaId_TipoAlvo_AlvoId",
                table: "ContasAvaliacoes");

            migrationBuilder.DropIndex(
                name: "IX_ContasAvaliacoes_TipoAlvo_AlvoId_AtualizadoEm",
                table: "ContasAvaliacoes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ContasAvaliacoes_Comentario",
                table: "ContasAvaliacoes");

            migrationBuilder.DropColumn(
                name: "AvaliacoesBloqueadasEm",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "Comentario",
                table: "ContasAvaliacoes");

            migrationBuilder.DropColumn(
                name: "OcultaEm",
                table: "ContasAvaliacoes");

            migrationBuilder.CreateIndex(
                name: "IX_ContasAvaliacoes_AlvoId_CriadoEm",
                table: "ContasAvaliacoes",
                columns: new[] { "AlvoId", "CriadoEm" });

            migrationBuilder.CreateIndex(
                name: "IX_ContasAvaliacoes_ContaId_AlvoId",
                table: "ContasAvaliacoes",
                columns: new[] { "ContaId", "AlvoId" },
                unique: true,
                filter: "\"ApagadoEm\" IS NULL");
        }
    }
}
