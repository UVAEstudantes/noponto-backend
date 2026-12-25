using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations
{
    /// <inheritdoc />
    public partial class ContaNomeExibicao : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "NomeExibicao",
                table: "ContasUsuarios",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NomeExibicaoNormalizado",
                table: "ContasUsuarios",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ContasUsuarios_NomeExibicaoNormalizado",
                table: "ContasUsuarios",
                column: "NomeExibicaoNormalizado",
                unique: true,
                filter: "\"NomeExibicaoNormalizado\" IS NOT NULL AND \"ApagadaEm\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ContasUsuarios_NomeExibicaoNormalizado",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "NomeExibicao",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "NomeExibicaoNormalizado",
                table: "ContasUsuarios");
        }
    }
}
