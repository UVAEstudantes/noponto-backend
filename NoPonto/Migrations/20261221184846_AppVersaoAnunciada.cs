using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations
{
    // Versao anunciada do app persistida: tabela nova com uma linha por
    // versao (indice unico), url da release, url direta do APK, tamanho
    // e SHA-256 para o download dentro do app, e carimbo do push de
    // anuncio para nao disparar duas vezes. Aditiva: a API anterior
    // ignora a tabela e a leitura cai para a variavel de ambiente.
    /// <inheritdoc />
    public partial class AppVersaoAnunciada : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AppVersoesAnunciadas",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Versao = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    UrlApk = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    TamanhoBytes = table.Column<long>(type: "bigint", nullable: true),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CriadoEmUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AtualizadoEmUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PushEnviadoEmUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppVersoesAnunciadas", x => x.Id);
                    table.CheckConstraint("CK_AppVersoesAnunciadas_Sha256", "\"Sha256\" IS NULL OR \"Sha256\" ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("CK_AppVersoesAnunciadas_Tamanho", "\"TamanhoBytes\" IS NULL OR \"TamanhoBytes\" > 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_AppVersoesAnunciadas_CriadoEmUtc",
                table: "AppVersoesAnunciadas",
                column: "CriadoEmUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AppVersoesAnunciadas_Versao",
                table: "AppVersoesAnunciadas",
                column: "Versao",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AppVersoesAnunciadas");
        }
    }
}
