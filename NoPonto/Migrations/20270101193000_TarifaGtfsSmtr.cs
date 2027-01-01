using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations
{
    /// <inheritdoc />
    public partial class TarifaGtfsSmtr : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Fonte nova da importacao GTFS escopada: o check e recriado
            // mais largo, sem tocar em nenhuma linha existente.
            migrationBuilder.DropCheckConstraint(
                name: "CK_Tarifas_Fonte",
                table: "Tarifas");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Tarifas_Fonte",
                table: "Tarifas",
                sql: "\"Fonte\" IN ('MANUAL','ARCGIS_SPPO','GTFS_SMTR')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Tarifas_Fonte",
                table: "Tarifas");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Tarifas_Fonte",
                table: "Tarifas",
                sql: "\"Fonte\" IN ('MANUAL','ARCGIS_SPPO')");
        }
    }
}
