using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations
{
    /// <inheritdoc />
    public partial class AuditoriaAdminEstrutura : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AuditoriaAdminEstrutura",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CriadoEmUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Ator = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Acao = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    EntidadeTipo = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    EntidadeId = table.Column<Guid>(type: "uuid", nullable: false),
                    LinhaId = table.Column<Guid>(type: "uuid", nullable: true),
                    PadraoOperacionalId = table.Column<Guid>(type: "uuid", nullable: true),
                    PadraoVersaoAnteriorId = table.Column<Guid>(type: "uuid", nullable: true),
                    PadraoVersaoNovaId = table.Column<Guid>(type: "uuid", nullable: true),
                    ParadaId = table.Column<Guid>(type: "uuid", nullable: true),
                    Antes = table.Column<string>(type: "jsonb", nullable: true),
                    Depois = table.Column<string>(type: "jsonb", nullable: true),
                    Justificativa = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditoriaAdminEstrutura", x => x.Id);
                    table.CheckConstraint("CK_AuditoriaAdminEstrutura_Ator", "\"Ator\" IN ('sessao','chave')");
                    table.CheckConstraint("CK_AuditoriaAdminEstrutura_Justificativa", "\"Justificativa\" IS NULL OR char_length(\"Justificativa\") <= 1000");
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuditoriaAdminEstrutura_CriadoEmUtc",
                table: "AuditoriaAdminEstrutura",
                column: "CriadoEmUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AuditoriaAdminEstrutura_LinhaId",
                table: "AuditoriaAdminEstrutura",
                column: "LinhaId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditoriaAdminEstrutura_PadraoOperacionalId",
                table: "AuditoriaAdminEstrutura",
                column: "PadraoOperacionalId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditoriaAdminEstrutura_ParadaId",
                table: "AuditoriaAdminEstrutura",
                column: "ParadaId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuditoriaAdminEstrutura");
        }
    }
}
