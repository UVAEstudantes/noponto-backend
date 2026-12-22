using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NetTopologySuite.Geometries;

#nullable disable

namespace NoPonto.Migrations
{
    // Auditoria de tracado fora da rua (metrica principal e
    // janela-atalho complementar), semaforos por trecho, lote de
    // importacao em staging e origem/curadoria de POI. So aditiva:
    // tabelas novas e colunas novas com padrao em Pois/PoiParadas, que
    // estao vazias; a API anterior ignora tudo. Leitura publica de POI
    // nasce desligada (Pois:Enabled=false).
    /// <inheritdoc />
    public partial class AuditoriaTracadoSemaforosPois : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Destaque",
                table: "Pois",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "EditadoManualmente",
                table: "Pois",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Origem",
                table: "Pois",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "OSM");

            migrationBuilder.AddColumn<string>(
                name: "OsmCategoria",
                table: "Pois",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "OsmId",
                table: "Pois",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OsmNome",
                table: "Pois",
                type: "character varying(240)",
                maxLength: 240,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OsmTipo",
                table: "Pois",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StatusCuradoria",
                table: "Pois",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "ATIVO");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "UltimaVezVistoOsmEmUtc",
                table: "Pois",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "DistanciaAPeMetros",
                table: "PoiParadas",
                type: "double precision",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AuditoriaTracadoExecucoes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    GeradoEmUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ImportadoEmUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Fonte = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Criterio = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    ConteudoHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Relatorio = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditoriaTracadoExecucoes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ImportacoesLoteAdmin",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Tipo = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ConteudoHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Payload = table.Column<string>(type: "jsonb", nullable: false),
                    Relatorio = table.Column<string>(type: "jsonb", nullable: false),
                    CriadoPor = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    CriadoEmUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AplicadoEmUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AplicadoPor = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportacoesLoteAdmin", x => x.Id);
                    table.CheckConstraint("CK_ImportacoesLoteAdmin_Status", "\"Status\" IN ('PENDENTE','APLICADO','DESCARTADO')");
                    table.CheckConstraint("CK_ImportacoesLoteAdmin_Tipo", "\"Tipo\" IN ('AUDITORIA_TRACADO','SEMAFOROS','POIS')");
                });

            migrationBuilder.CreateTable(
                name: "SemaforosTrecho",
                columns: table => new
                {
                    PadraoVersaoId = table.Column<Guid>(type: "uuid", nullable: false),
                    OcorrenciaOrigemId = table.Column<Guid>(type: "uuid", nullable: false),
                    OcorrenciaDestinoId = table.Column<Guid>(type: "uuid", nullable: false),
                    Quantidade = table.Column<int>(type: "integer", nullable: false),
                    Fonte = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    AtualizadoEmUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SemaforosTrecho", x => new { x.PadraoVersaoId, x.OcorrenciaOrigemId, x.OcorrenciaDestinoId });
                    table.CheckConstraint("CK_SemaforosTrecho_Quantidade", "\"Quantidade\" >= 0");
                    table.ForeignKey(
                        name: "FK_SemaforosTrecho_OcorrenciasParadasPadroes_OcorrenciaDestino~",
                        column: x => x.OcorrenciaDestinoId,
                        principalTable: "OcorrenciasParadasPadroes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SemaforosTrecho_OcorrenciasParadasPadroes_OcorrenciaOrigemId",
                        column: x => x.OcorrenciaOrigemId,
                        principalTable: "OcorrenciasParadasPadroes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SemaforosTrecho_PadroesVersoes_PadraoVersaoId",
                        column: x => x.PadraoVersaoId,
                        principalTable: "PadroesVersoes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AuditoriaTracadoProblemas",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ExecucaoId = table.Column<Guid>(type: "uuid", nullable: false),
                    PadraoVersaoId = table.Column<Guid>(type: "uuid", nullable: false),
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Gravidade = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Classe = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false, defaultValue: "FORA_DA_RUA"),
                    JaForaDoDetalhe = table.Column<bool>(type: "boolean", nullable: false),
                    RazaoCaminhoMalha = table.Column<double>(type: "double precision", nullable: true),
                    ExcessoMetros = table.Column<double>(type: "double precision", nullable: true),
                    DesvioDaRotaMetros = table.Column<double>(type: "double precision", nullable: true),
                    CaminhoRuaMetros = table.Column<double>(type: "double precision", nullable: true),
                    SemRotaAteTeto = table.Column<bool>(type: "boolean", nullable: false),
                    FracaoTransicao = table.Column<double>(type: "double precision", nullable: true),
                    ProvavelTransicaoTerminal = table.Column<bool>(type: "boolean", nullable: false),
                    ProvavelTunel = table.Column<bool>(type: "boolean", nullable: false),
                    LocalChave = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false, defaultValue: ""),
                    NivelGravidade = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    DistanciaMaximaMetros = table.Column<double>(type: "double precision", nullable: false),
                    DistanciaMediaMetros = table.Column<double>(type: "double precision", nullable: false),
                    ExtensaoMetros = table.Column<double>(type: "double precision", nullable: false),
                    InicioMetros = table.Column<double>(type: "double precision", nullable: false),
                    FimMetros = table.Column<double>(type: "double precision", nullable: false),
                    Score = table.Column<double>(type: "double precision", nullable: false),
                    Centro = table.Column<Point>(type: "geometry(Point,4326)", nullable: false),
                    PiorPonto = table.Column<Point>(type: "geometry(Point,4326)", nullable: false),
                    GeometriaTrecho = table.Column<LineString>(type: "geometry(LineString,4326)", nullable: true),
                    GeometriaRuaSugerida = table.Column<LineString>(type: "geometry(LineString,4326)", nullable: true),
                    RuaMaisProxima = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: true),
                    TipoRuaMaisProxima = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    ProvavelViaInterna = table.Column<bool>(type: "boolean", nullable: false),
                    FracaoViaInterna = table.Column<double>(type: "double precision", nullable: false),
                    ParadaAnteriorId = table.Column<Guid>(type: "uuid", nullable: true),
                    ParadaAnteriorNome = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: true),
                    ParadaAnteriorOrdem = table.Column<int>(type: "integer", nullable: true),
                    ParadaSeguinteId = table.Column<Guid>(type: "uuid", nullable: true),
                    ParadaSeguinteNome = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: true),
                    ParadaSeguinteOrdem = table.Column<int>(type: "integer", nullable: true),
                    CriadoEmUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AtualizadoEmUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AceitoEmUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AceitoPor = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    JustificativaAceite = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditoriaTracadoProblemas", x => x.Id);
                    table.CheckConstraint("CK_AuditoriaTracadoProblemas_Classe", "\"Classe\" IN ('FORA_DA_RUA','CORTE_PROVAVEL','SEM_CONEXAO_NA_MALHA')");
                    table.CheckConstraint("CK_AuditoriaTracadoProblemas_FracaoViaInterna", "\"FracaoViaInterna\" >= 0 AND \"FracaoViaInterna\" <= 1");
                    table.CheckConstraint("CK_AuditoriaTracadoProblemas_Gravidade", "\"Gravidade\" IN ('FORTE','MEDIO','DETALHE')");
                    table.CheckConstraint("CK_AuditoriaTracadoProblemas_Medidas", "\"DistanciaMaximaMetros\" >= 0 AND \"DistanciaMediaMetros\" >= 0 AND \"ExtensaoMetros\" >= 0 AND \"InicioMetros\" >= 0 AND \"FimMetros\" >= \"InicioMetros\"");
                    table.CheckConstraint("CK_AuditoriaTracadoProblemas_Status", "\"Status\" IN ('ABERTO','ACEITO')");
                    table.ForeignKey(
                        name: "FK_AuditoriaTracadoProblemas_AuditoriaTracadoExecucoes_Execuca~",
                        column: x => x.ExecucaoId,
                        principalTable: "AuditoriaTracadoExecucoes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AuditoriaTracadoProblemas_PadroesVersoes_PadraoVersaoId",
                        column: x => x.PadraoVersaoId,
                        principalTable: "PadroesVersoes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Pois_OsmTipo_OsmId",
                table: "Pois",
                columns: new[] { "OsmTipo", "OsmId" },
                unique: true,
                filter: "\"OsmTipo\" IS NOT NULL AND \"OsmId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Pois_StatusCuradoria_Categoria",
                table: "Pois",
                columns: new[] { "StatusCuradoria", "Categoria" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Pois_Origem",
                table: "Pois",
                sql: "\"Origem\" IN ('OSM','MANUAL')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Pois_Osm",
                table: "Pois",
                sql: "(\"OsmTipo\" IS NULL AND \"OsmId\" IS NULL) OR (\"OsmTipo\" IN ('node','way','relation') AND \"OsmId\" > 0)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Pois_StatusCuradoria",
                table: "Pois",
                sql: "\"StatusCuradoria\" IN ('ATIVO','OCULTO','SUMIDO_OSM')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PoiParadas_Distancias",
                table: "PoiParadas",
                sql: "\"DistanciaMetros\" >= 0 AND (\"DistanciaAPeMetros\" IS NULL OR \"DistanciaAPeMetros\" >= 0)");

            migrationBuilder.CreateIndex(
                name: "IX_AuditoriaTracadoExecucoes_ConteudoHash",
                table: "AuditoriaTracadoExecucoes",
                column: "ConteudoHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuditoriaTracadoExecucoes_ImportadoEmUtc",
                table: "AuditoriaTracadoExecucoes",
                column: "ImportadoEmUtc");

            migrationBuilder.CreateIndex(
                name: "IX_AuditoriaTracadoProblemas_Centro",
                table: "AuditoriaTracadoProblemas",
                column: "Centro")
                .Annotation("Npgsql:IndexMethod", "GIST");

            migrationBuilder.CreateIndex(
                name: "IX_AuditoriaTracadoProblemas_Classe_Status",
                table: "AuditoriaTracadoProblemas",
                columns: new[] { "Classe", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditoriaTracadoProblemas_ExecucaoId",
                table: "AuditoriaTracadoProblemas",
                column: "ExecucaoId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditoriaTracadoProblemas_LocalChave_Status",
                table: "AuditoriaTracadoProblemas",
                columns: new[] { "LocalChave", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditoriaTracadoProblemas_PadraoVersaoId_Hash",
                table: "AuditoriaTracadoProblemas",
                columns: new[] { "PadraoVersaoId", "Hash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuditoriaTracadoProblemas_Status_NivelGravidade_Score",
                table: "AuditoriaTracadoProblemas",
                columns: new[] { "Status", "NivelGravidade", "Score" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportacoesLoteAdmin_Status_CriadoEmUtc",
                table: "ImportacoesLoteAdmin",
                columns: new[] { "Status", "CriadoEmUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportacoesLoteAdmin_Tipo_ConteudoHash",
                table: "ImportacoesLoteAdmin",
                columns: new[] { "Tipo", "ConteudoHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SemaforosTrecho_OcorrenciaDestinoId",
                table: "SemaforosTrecho",
                column: "OcorrenciaDestinoId");

            migrationBuilder.CreateIndex(
                name: "IX_SemaforosTrecho_OcorrenciaOrigemId",
                table: "SemaforosTrecho",
                column: "OcorrenciaOrigemId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuditoriaTracadoProblemas");

            migrationBuilder.DropTable(
                name: "ImportacoesLoteAdmin");

            migrationBuilder.DropTable(
                name: "SemaforosTrecho");

            migrationBuilder.DropTable(
                name: "AuditoriaTracadoExecucoes");

            migrationBuilder.DropIndex(
                name: "IX_Pois_OsmTipo_OsmId",
                table: "Pois");

            migrationBuilder.DropIndex(
                name: "IX_Pois_StatusCuradoria_Categoria",
                table: "Pois");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Pois_Origem",
                table: "Pois");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Pois_Osm",
                table: "Pois");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Pois_StatusCuradoria",
                table: "Pois");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PoiParadas_Distancias",
                table: "PoiParadas");

            migrationBuilder.DropColumn(
                name: "Destaque",
                table: "Pois");

            migrationBuilder.DropColumn(
                name: "EditadoManualmente",
                table: "Pois");

            migrationBuilder.DropColumn(
                name: "Origem",
                table: "Pois");

            migrationBuilder.DropColumn(
                name: "OsmCategoria",
                table: "Pois");

            migrationBuilder.DropColumn(
                name: "OsmId",
                table: "Pois");

            migrationBuilder.DropColumn(
                name: "OsmNome",
                table: "Pois");

            migrationBuilder.DropColumn(
                name: "OsmTipo",
                table: "Pois");

            migrationBuilder.DropColumn(
                name: "StatusCuradoria",
                table: "Pois");

            migrationBuilder.DropColumn(
                name: "UltimaVezVistoOsmEmUtc",
                table: "Pois");

            migrationBuilder.DropColumn(
                name: "DistanciaAPeMetros",
                table: "PoiParadas");
        }
    }
}
