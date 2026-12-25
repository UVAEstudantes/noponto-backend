using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations
{
    /// <inheritdoc />
    public partial class ContaNickSenha : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ContasUsuarios",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Nick = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    NickNormalizado = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SenhaHash = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    CriadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UltimoAcessoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ApagadaEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContasUsuarios", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NicksReservados",
                columns: table => new
                {
                    NickNormalizado = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ReservadoAte = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CriadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NicksReservados", x => x.NickNormalizado);
                });

            migrationBuilder.CreateTable(
                name: "ContasAvaliacoes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ContaId = table.Column<Guid>(type: "uuid", nullable: false),
                    TipoAlvo = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    AlvoId = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Modal = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Nota = table.Column<int>(type: "integer", nullable: false),
                    Etiquetas = table.Column<string>(type: "jsonb", nullable: true),
                    CriadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AtualizadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ApagadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContasAvaliacoes", x => x.Id);
                    table.CheckConstraint("CK_ContasAvaliacoes_Etiquetas", "\"Etiquetas\" IS NULL OR jsonb_typeof(\"Etiquetas\") = 'array'");
                    table.CheckConstraint("CK_ContasAvaliacoes_Nota", "\"Nota\" >= 1 AND \"Nota\" <= 5");
                    table.CheckConstraint("CK_ContasAvaliacoes_TipoAlvo", "\"TipoAlvo\" IN ('linha','parada')");
                    table.ForeignKey(
                        name: "FK_ContasAvaliacoes_ContasUsuarios_ContaId",
                        column: x => x.ContaId,
                        principalTable: "ContasUsuarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ContasCodigosRecuperacao",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ContaId = table.Column<Guid>(type: "uuid", nullable: false),
                    CodigoHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CriadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UsadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RevogadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContasCodigosRecuperacao", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ContasCodigosRecuperacao_ContasUsuarios_ContaId",
                        column: x => x.ContaId,
                        principalTable: "ContasUsuarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ContasFavoritos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ContaId = table.Column<Guid>(type: "uuid", nullable: false),
                    TipoAlvo = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    AlvoId = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Modal = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Ordem = table.Column<int>(type: "integer", nullable: false),
                    Versao = table.Column<long>(type: "bigint", nullable: false),
                    CriadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AtualizadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ApagadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContasFavoritos", x => x.Id);
                    table.CheckConstraint("CK_ContasFavoritos_TipoAlvo", "\"TipoAlvo\" IN ('linha','parada')");
                    table.ForeignKey(
                        name: "FK_ContasFavoritos_ContasUsuarios_ContaId",
                        column: x => x.ContaId,
                        principalTable: "ContasUsuarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ContasSessoes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ContaId = table.Column<Guid>(type: "uuid", nullable: false),
                    TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    InstalacaoId = table.Column<Guid>(type: "uuid", nullable: true),
                    CriadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UltimoUsoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiraEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RevogadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContasSessoes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ContasSessoes_ContasUsuarios_ContaId",
                        column: x => x.ContaId,
                        principalTable: "ContasUsuarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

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

            migrationBuilder.CreateIndex(
                name: "IX_ContasCodigosRecuperacao_CodigoHash",
                table: "ContasCodigosRecuperacao",
                column: "CodigoHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ContasCodigosRecuperacao_ContaId_CriadoEm",
                table: "ContasCodigosRecuperacao",
                columns: new[] { "ContaId", "CriadoEm" });

            migrationBuilder.CreateIndex(
                name: "IX_ContasFavoritos_ContaId_AlvoId",
                table: "ContasFavoritos",
                columns: new[] { "ContaId", "AlvoId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ContasFavoritos_ContaId_Ordem",
                table: "ContasFavoritos",
                columns: new[] { "ContaId", "Ordem" });

            migrationBuilder.CreateIndex(
                name: "IX_ContasSessoes_ContaId_ExpiraEm",
                table: "ContasSessoes",
                columns: new[] { "ContaId", "ExpiraEm" });

            migrationBuilder.CreateIndex(
                name: "IX_ContasSessoes_TokenHash",
                table: "ContasSessoes",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ContasUsuarios_NickNormalizado",
                table: "ContasUsuarios",
                column: "NickNormalizado",
                unique: true,
                filter: "\"NickNormalizado\" IS NOT NULL AND \"ApagadaEm\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_NicksReservados_ReservadoAte",
                table: "NicksReservados",
                column: "ReservadoAte");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ContasAvaliacoes");

            migrationBuilder.DropTable(
                name: "ContasCodigosRecuperacao");

            migrationBuilder.DropTable(
                name: "ContasFavoritos");

            migrationBuilder.DropTable(
                name: "ContasSessoes");

            migrationBuilder.DropTable(
                name: "NicksReservados");

            migrationBuilder.DropTable(
                name: "ContasUsuarios");
        }
    }
}
