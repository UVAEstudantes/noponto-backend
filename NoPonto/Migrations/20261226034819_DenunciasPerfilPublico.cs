using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations
{
    /// <inheritdoc />
    public partial class DenunciasPerfilPublico : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AvatarCor",
                table: "ContasUsuarios",
                type: "character varying(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AvatarOpcao",
                table: "ContasUsuarios",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AvatarTipo",
                table: "ContasUsuarios",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "iniciais");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "BanidaEm",
                table: "ContasUsuarios",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Instagram",
                table: "ContasUsuarios",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NomePerfil",
                table: "ContasUsuarios",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "PerfilPublico",
                table: "ContasUsuarios",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SuspensaAte",
                table: "ContasUsuarios",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TrocaNomeObrigatoriaEm",
                table: "ContasUsuarios",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ContasDenuncias",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DenuncianteContaId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContaAlvoId = table.Column<Guid>(type: "uuid", nullable: false),
                    AvaliacaoId = table.Column<Guid>(type: "uuid", nullable: true),
                    TipoAlvo = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Motivo = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Detalhe = table.Column<string>(type: "character varying(280)", maxLength: 280, nullable: true),
                    NomeExibicaoAlvo = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ComentarioAlvo = table.Column<string>(type: "character varying(280)", maxLength: 280, nullable: true),
                    Status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false, defaultValue: "pendente"),
                    AcaoDecisao = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                    ObservacaoDecisao = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CriadoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DecididoEm = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContasDenuncias", x => x.Id);
                    table.CheckConstraint("CK_ContasDenuncias_AcaoDecisao", "\"AcaoDecisao\" IS NULL OR \"AcaoDecisao\" IN ('recusar','ocultar','obrigar_troca_nome','bloquear_avaliacoes','suspender','banir')");
                    table.CheckConstraint("CK_ContasDenuncias_Decisao", "(\"Status\" = 'pendente' AND \"AcaoDecisao\" IS NULL AND \"DecididoEm\" IS NULL) OR (\"Status\" <> 'pendente' AND \"AcaoDecisao\" IS NOT NULL AND \"DecididoEm\" IS NOT NULL)");
                    table.CheckConstraint("CK_ContasDenuncias_Detalhe", "\"Detalhe\" IS NULL OR char_length(\"Detalhe\") <= 280");
                    table.CheckConstraint("CK_ContasDenuncias_Motivo", "\"Motivo\" IN ('spam','ofensivo','assedio','discurso_odio','dados_pessoais','informacao_falsa','nome_inadequado','instagram_inadequado','avatar_inadequado','impersonacao','outro')");
                    table.CheckConstraint("CK_ContasDenuncias_Status", "\"Status\" IN ('pendente','recusada','resolvida')");
                    table.CheckConstraint("CK_ContasDenuncias_TipoAlvo", "\"TipoAlvo\" IN ('comentario','perfil')");
                    table.ForeignKey(
                        name: "FK_ContasDenuncias_ContasAvaliacoes_AvaliacaoId",
                        column: x => x.AvaliacaoId,
                        principalTable: "ContasAvaliacoes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ContasDenuncias_ContasUsuarios_ContaAlvoId",
                        column: x => x.ContaAlvoId,
                        principalTable: "ContasUsuarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ContasDenuncias_ContasUsuarios_DenuncianteContaId",
                        column: x => x.DenuncianteContaId,
                        principalTable: "ContasUsuarios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ContasUsuarios_SuspensaAte",
                table: "ContasUsuarios",
                column: "SuspensaAte");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ContasUsuarios_Avatar",
                table: "ContasUsuarios",
                sql: "(\"AvatarTipo\" = 'opcao') = (\"AvatarOpcao\" IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ContasUsuarios_AvatarOpcao",
                table: "ContasUsuarios",
                sql: "\"AvatarOpcao\" IS NULL OR \"AvatarOpcao\" IN ('onibus','vlt','trem','barca','ponto')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ContasUsuarios_AvatarTipo",
                table: "ContasUsuarios",
                sql: "\"AvatarTipo\" IN ('iniciais','opcao')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ContasUsuarios_PerfilPublico",
                table: "ContasUsuarios",
                sql: "\"PerfilPublico\" = FALSE OR \"NomePerfil\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ContasDenuncias_AvaliacaoId",
                table: "ContasDenuncias",
                column: "AvaliacaoId");

            migrationBuilder.CreateIndex(
                name: "IX_ContasDenuncias_ContaAlvoId_CriadoEm",
                table: "ContasDenuncias",
                columns: new[] { "ContaAlvoId", "CriadoEm" });

            migrationBuilder.CreateIndex(
                name: "IX_ContasDenuncias_DenuncianteContaId_AvaliacaoId",
                table: "ContasDenuncias",
                columns: new[] { "DenuncianteContaId", "AvaliacaoId" },
                unique: true,
                filter: "\"Status\" = 'pendente' AND \"AvaliacaoId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ContasDenuncias_DenuncianteContaId_ContaAlvoId",
                table: "ContasDenuncias",
                columns: new[] { "DenuncianteContaId", "ContaAlvoId" },
                unique: true,
                filter: "\"Status\" = 'pendente' AND \"TipoAlvo\" = 'perfil'");

            migrationBuilder.CreateIndex(
                name: "IX_ContasDenuncias_DenuncianteContaId_CriadoEm",
                table: "ContasDenuncias",
                columns: new[] { "DenuncianteContaId", "CriadoEm" });

            migrationBuilder.CreateIndex(
                name: "IX_ContasDenuncias_Status_CriadoEm",
                table: "ContasDenuncias",
                columns: new[] { "Status", "CriadoEm" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ContasDenuncias");

            migrationBuilder.DropIndex(
                name: "IX_ContasUsuarios_SuspensaAte",
                table: "ContasUsuarios");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ContasUsuarios_Avatar",
                table: "ContasUsuarios");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ContasUsuarios_AvatarOpcao",
                table: "ContasUsuarios");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ContasUsuarios_AvatarTipo",
                table: "ContasUsuarios");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ContasUsuarios_PerfilPublico",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "AvatarCor",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "AvatarOpcao",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "AvatarTipo",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "BanidaEm",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "Instagram",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "NomePerfil",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "PerfilPublico",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "SuspensaAte",
                table: "ContasUsuarios");

            migrationBuilder.DropColumn(
                name: "TrocaNomeObrigatoriaEm",
                table: "ContasUsuarios");
        }
    }
}
