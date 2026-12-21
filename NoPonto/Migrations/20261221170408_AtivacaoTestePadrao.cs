using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations
{
    // Ativacao em teste de versao de padrao: quatro colunas anulaveis
    // em PadroesOperacionais (versao em teste, anterior guardada e
    // prazo), indice parcial de expiracao, FKs compostas e check de
    // consistencia do teste. O unico DROP e o check de ator da
    // auditoria, recriado mais largo para aceitar 'sistema'
    // (expiracao automatica); liberado em migrations-liberadas.txt.
    /// <inheritdoc />
    public partial class AtivacaoTestePadrao : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AuditoriaAdminEstrutura_Ator",
                table: "AuditoriaAdminEstrutura");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TesteExpiraEmUtc",
                table: "PadroesOperacionais",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TesteIniciadoEmUtc",
                table: "PadroesOperacionais",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TesteVersaoAnteriorId",
                table: "PadroesOperacionais",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TesteVersaoId",
                table: "PadroesOperacionais",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_PadroesOperacionais_Id_TesteVersaoAnteriorId",
                table: "PadroesOperacionais",
                columns: new[] { "Id", "TesteVersaoAnteriorId" });

            migrationBuilder.CreateIndex(
                name: "IX_PadroesOperacionais_Id_TesteVersaoId",
                table: "PadroesOperacionais",
                columns: new[] { "Id", "TesteVersaoId" });

            migrationBuilder.CreateIndex(
                name: "IX_PadroesOperacionais_TesteExpiraEmUtc",
                table: "PadroesOperacionais",
                column: "TesteExpiraEmUtc",
                filter: "\"TesteExpiraEmUtc\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PadroesOperacionais_Teste",
                table: "PadroesOperacionais",
                sql: "(\"TesteVersaoId\" IS NULL AND \"TesteVersaoAnteriorId\" IS NULL AND \"TesteIniciadoEmUtc\" IS NULL AND \"TesteExpiraEmUtc\" IS NULL) OR (\"TesteVersaoId\" IS NOT NULL AND \"TesteIniciadoEmUtc\" IS NOT NULL AND \"TesteExpiraEmUtc\" IS NOT NULL AND \"TesteExpiraEmUtc\" > \"TesteIniciadoEmUtc\")");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AuditoriaAdminEstrutura_Ator",
                table: "AuditoriaAdminEstrutura",
                sql: "\"Ator\" IN ('sessao','chave','sistema')");

            migrationBuilder.AddForeignKey(
                name: "FK_PadroesOperacionais_PadroesVersoes_TesteVersaoAnteriorId",
                table: "PadroesOperacionais",
                columns: new[] { "Id", "TesteVersaoAnteriorId" },
                principalTable: "PadroesVersoes",
                principalColumns: new[] { "PadraoOperacionalId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_PadroesOperacionais_PadroesVersoes_TesteVersaoId",
                table: "PadroesOperacionais",
                columns: new[] { "Id", "TesteVersaoId" },
                principalTable: "PadroesVersoes",
                principalColumns: new[] { "PadraoOperacionalId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PadroesOperacionais_PadroesVersoes_TesteVersaoAnteriorId",
                table: "PadroesOperacionais");

            migrationBuilder.DropForeignKey(
                name: "FK_PadroesOperacionais_PadroesVersoes_TesteVersaoId",
                table: "PadroesOperacionais");

            migrationBuilder.DropIndex(
                name: "IX_PadroesOperacionais_Id_TesteVersaoAnteriorId",
                table: "PadroesOperacionais");

            migrationBuilder.DropIndex(
                name: "IX_PadroesOperacionais_Id_TesteVersaoId",
                table: "PadroesOperacionais");

            migrationBuilder.DropIndex(
                name: "IX_PadroesOperacionais_TesteExpiraEmUtc",
                table: "PadroesOperacionais");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PadroesOperacionais_Teste",
                table: "PadroesOperacionais");

            migrationBuilder.DropCheckConstraint(
                name: "CK_AuditoriaAdminEstrutura_Ator",
                table: "AuditoriaAdminEstrutura");

            migrationBuilder.DropColumn(
                name: "TesteExpiraEmUtc",
                table: "PadroesOperacionais");

            migrationBuilder.DropColumn(
                name: "TesteIniciadoEmUtc",
                table: "PadroesOperacionais");

            migrationBuilder.DropColumn(
                name: "TesteVersaoAnteriorId",
                table: "PadroesOperacionais");

            migrationBuilder.DropColumn(
                name: "TesteVersaoId",
                table: "PadroesOperacionais");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AuditoriaAdminEstrutura_Ator",
                table: "AuditoriaAdminEstrutura",
                sql: "\"Ator\" IN ('sessao','chave')");
        }
    }
}
