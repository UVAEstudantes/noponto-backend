using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations
{
    /// <inheritdoc />
    public partial class ConquistasConta : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BannerPerfil",
                table: "ContasUsuarios",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "baia");

            migrationBuilder.AddColumn<string>(
                name: "CorBannerPerfil",
                table: "ContasUsuarios",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "dourado");

            migrationBuilder.CreateTable(
                name: "ContasConquistas",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ContaId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConquistaId = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    DestaqueOrdem = table.Column<int>(type: "integer", nullable: true),
                    DesbloqueadaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContasConquistas", x => x.Id);
                    table.CheckConstraint("CK_ContasConquistas_DestaqueOrdem", "\"DestaqueOrdem\" IS NULL OR (\"DestaqueOrdem\" >= 0 AND \"DestaqueOrdem\" <= 2)");
                    table.ForeignKey(
                        name: "FK_ContasConquistas_ContasUsuarios_ContaId",
                        column: x => x.ContaId,
                        principalTable: "ContasUsuarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_ContasUsuarios_BannerPerfil",
                table: "ContasUsuarios",
                sql: "\"BannerPerfil\" IN ('baia','ceu','busao','trilhos','farol')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ContasUsuarios_CorBannerPerfil",
                table: "ContasUsuarios",
                sql: "\"CorBannerPerfil\" IN ('dourado','azul','verde','turquesa','roxo','coral')");

            migrationBuilder.CreateIndex(
                name: "IX_ContasConquistas_ConquistaId",
                table: "ContasConquistas",
                column: "ConquistaId");

            migrationBuilder.CreateIndex(
                name: "IX_ContasConquistas_ContaId_ConquistaId",
                table: "ContasConquistas",
                columns: new[] { "ContaId", "ConquistaId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ContasConquistas");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ContasUsuarios_BannerPerfil",
                table: "ContasUsuarios");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ContasUsuarios_CorBannerPerfil",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "BannerPerfil",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "CorBannerPerfil",
                table: "ContasUsuarios");
        }
    }
}
