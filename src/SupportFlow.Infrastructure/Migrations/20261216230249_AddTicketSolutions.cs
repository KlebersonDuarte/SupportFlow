using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SupportFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTicketSolutions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_TicketHistory_TicketId_Id",
                table: "TicketHistory",
                columns: new[] { "TicketId", "Id" });

            migrationBuilder.CreateTable(
                name: "TicketSolutions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TicketId = table.Column<long>(type: "bigint", nullable: false),
                    HistoryId = table.Column<long>(type: "bigint", nullable: false),
                    Content = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TicketSolutions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TicketSolutions_TicketHistory_TicketId_HistoryId",
                        columns: x => new { x.TicketId, x.HistoryId },
                        principalTable: "TicketHistory",
                        principalColumns: new[] { "TicketId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TicketSolutions_Tickets_TicketId",
                        column: x => x.TicketId,
                        principalTable: "Tickets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TicketSolutions_HistoryId",
                table: "TicketSolutions",
                column: "HistoryId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TicketSolutions_TicketId_HistoryId",
                table: "TicketSolutions",
                columns: new[] { "TicketId", "HistoryId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TicketSolutions");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_TicketHistory_TicketId_Id",
                table: "TicketHistory");
        }
    }
}
