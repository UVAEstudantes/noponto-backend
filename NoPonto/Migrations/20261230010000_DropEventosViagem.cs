using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoPonto.Migrations
{
    /// <inheritdoc />
    public partial class DropEventosViagem : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Journal parou de receber escrita no PR #229. So mergear/deployar
            // depois do dump de EventosViagem no HD, com sha256 e restauracao
            // de teste conferidos; o backup pre-migration exclui os dados
            // desta tabela e nao substitui esse arquivo.
            migrationBuilder.DropTable(
                name: "EventosViagem");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Recria somente a estrutura. Os dados voltam restaurando o dump
            // arquivado no HD; nao ha como inventar o journal apagado.
            migrationBuilder.CreateTable(
                name: "EventosViagem",
                columns: table => new
                {
                    EventId = table.Column<string>(type: "text", nullable: false),
                    Tipo = table.Column<string>(type: "text", nullable: false),
                    Payload = table.Column<string>(type: "jsonb", nullable: false),
                    TimestampEvento = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EventosViagem", x => x.EventId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EventosViagem_TimestampEvento",
                table: "EventosViagem",
                column: "TimestampEvento");
        }
    }
}
