using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SupportFlow.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class TrackTicketAssignments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "FromAssigneeId",
                table: "TicketHistory",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ToAssigneeId",
                table: "TicketHistory",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_TicketHistory_FromAssigneeId",
                table: "TicketHistory",
                column: "FromAssigneeId");

            migrationBuilder.CreateIndex(
                name: "IX_TicketHistory_ToAssigneeId",
                table: "TicketHistory",
                column: "ToAssigneeId");

            migrationBuilder.AddForeignKey(
                name: "FK_TicketHistory_Users_FromAssigneeId",
                table: "TicketHistory",
                column: "FromAssigneeId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TicketHistory_Users_ToAssigneeId",
                table: "TicketHistory",
                column: "ToAssigneeId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_TicketHistory_Users_FromAssigneeId",
                table: "TicketHistory");

            migrationBuilder.DropForeignKey(
                name: "FK_TicketHistory_Users_ToAssigneeId",
                table: "TicketHistory");

            migrationBuilder.DropIndex(
                name: "IX_TicketHistory_FromAssigneeId",
                table: "TicketHistory");

            migrationBuilder.DropIndex(
                name: "IX_TicketHistory_ToAssigneeId",
                table: "TicketHistory");

            migrationBuilder.DropColumn(
                name: "FromAssigneeId",
                table: "TicketHistory");

            migrationBuilder.DropColumn(
                name: "ToAssigneeId",
                table: "TicketHistory");
        }
    }
}
