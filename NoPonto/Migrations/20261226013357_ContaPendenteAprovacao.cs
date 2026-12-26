using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations
{
    /// <inheritdoc />
    public partial class ContaPendenteAprovacao : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PendenciaInstalacaoId",
                table: "ContasUsuarios",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PendenciaMotivo",
                table: "ContasUsuarios",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PendenteAprovacaoAte",
                table: "ContasUsuarios",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ContasUsuarios_PendenteAprovacaoAte",
                table: "ContasUsuarios",
                column: "PendenteAprovacaoAte");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ContasUsuarios_PendenteAprovacaoAte",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "PendenciaInstalacaoId",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "PendenciaMotivo",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "PendenteAprovacaoAte",
                table: "ContasUsuarios");
        }
    }
}
