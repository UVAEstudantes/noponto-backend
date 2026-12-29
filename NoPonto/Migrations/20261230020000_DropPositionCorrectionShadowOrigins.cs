using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations
{
    /// <inheritdoc />
    public partial class DropPositionCorrectionShadowOrigins : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Experimento shadow de correcao de posicao: a escrita no banco
            // parou no PR #229 e o registro do pipeline nasce NoOp neste PR,
            // nenhuma flag religa a persistencia. So mergear/deployar depois
            // do dump integral de PositionCorrectionShadowOrigins no HD, com
            // sha256 e restauracao de teste conferidos; o backup
            // pre-migration exclui os dados desta tabela e nao substitui
            // esse arquivo. Libera ~6,3 GB do SSD.
            migrationBuilder.DropTable(
                name: "PositionCorrectionShadowOrigins");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Recria somente a estrutura. Os dados voltam restaurando o dump
            // arquivado no HD; nao ha como inventar as origens apagadas.
            migrationBuilder.CreateTable(
                name: "PositionCorrectionShadowOrigins",
                columns: table => new
                {
                    ShadowOriginId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ObservacaoId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ContractVersion = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    PolicyVersion = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    PolicyFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CausalStateVersion = table.Column<int>(type: "integer", nullable: false),
                    TimestampGpsOrigemUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Modal = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Provedor = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    OrdemVeiculo = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    CodigoLinha = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    SentidoId = table.Column<Guid>(type: "uuid", nullable: true),
                    ViagemId = table.Column<Guid>(type: "uuid", nullable: true),
                    PadraoVersaoId = table.Column<Guid>(type: "uuid", nullable: false),
                    OcorrenciaParadaPadraoId = table.Column<Guid>(type: "uuid", nullable: true),
                    Volta = table.Column<int>(type: "integer", nullable: true),
                    PosicaoB = table.Column<double>(type: "double precision", nullable: false),
                    ComprimentoRotaMetros = table.Column<double>(type: "double precision", nullable: false),
                    VelocidadeInstantaneaKmh = table.Column<double>(type: "double precision", nullable: true),
                    VelocidadeMediaLegacyKmh = table.Column<double>(type: "double precision", nullable: true),
                    EstadoMovimento = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    SamplesBeforeCap = table.Column<int>(type: "integer", nullable: true),
                    SamplesUsed = table.Column<int>(type: "integer", nullable: false),
                    MaxSamplesConfigured = table.Column<int>(type: "integer", nullable: false),
                    MaxSamplesReached = table.Column<bool>(type: "boolean", nullable: false),
                    RecebidoEmUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    PersistidoEmUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AmostrasCausais = table.Column<string>(type: "jsonb", nullable: false),
                    SinaisParada = table.Column<string>(type: "jsonb", nullable: false),
                    CandidateResults = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PositionCorrectionShadowOrigins", x => x.ShadowOriginId);
                    table.ForeignKey(
                        name: "FK_PositionCorrectionShadowOrigins_OcorrenciasParadasPadroes_O~",
                        column: x => x.OcorrenciaParadaPadraoId,
                        principalTable: "OcorrenciasParadasPadroes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PositionCorrectionShadowOrigins_PadroesVersoes_PadraoVersao~",
                        column: x => x.PadraoVersaoId,
                        principalTable: "PadroesVersoes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PositionCorrectionShadowOrigins_ObservacaoId",
                table: "PositionCorrectionShadowOrigins",
                column: "ObservacaoId");

            migrationBuilder.CreateIndex(
                name: "IX_PositionCorrectionShadowOrigins_OcorrenciaParadaPadraoId",
                table: "PositionCorrectionShadowOrigins",
                column: "OcorrenciaParadaPadraoId");

            migrationBuilder.CreateIndex(
                name: "IX_PositionCorrectionShadowOrigins_PadraoVersaoId",
                table: "PositionCorrectionShadowOrigins",
                column: "PadraoVersaoId");

            migrationBuilder.CreateIndex(
                name: "IX_PositionCorrectionShadowOrigins_PolicyFingerprint_Timestamp~",
                table: "PositionCorrectionShadowOrigins",
                columns: new[] { "PolicyFingerprint", "TimestampGpsOrigemUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PositionCorrectionShadowOrigins_TimestampGpsOrigemUtc",
                table: "PositionCorrectionShadowOrigins",
                column: "TimestampGpsOrigemUtc");
        }
    }
}
