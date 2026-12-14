using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Reservely.Reservation.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DurableBookings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [reservation].[Reservations])
                    THROW 51002, 'Legacy bookings require a fresh Stage 4 database.', 1;
                """);

            migrationBuilder.AddColumn<Guid>(
                name: "BookingId",
                schema: "reservation",
                table: "Reservations",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "HoldId",
                schema: "reservation",
                table: "Reservations",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateTable(
                name: "BookingOperations",
                schema: "reservation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    Key = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BookingId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CancelId = table.Column<int>(type: "int", nullable: true),
                    FlightId = table.Column<int>(type: "int", nullable: false),
                    SeatCount = table.Column<int>(type: "int", nullable: false),
                    ClassCode = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ExpectedPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    NextAttemptUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    Version = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    HoldId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Snapshot = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Phase = table.Column<int>(type: "int", nullable: false),
                    ReservationId = table.Column<int>(type: "int", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BookingOperations", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Reservations_BookingId",
                schema: "reservation",
                table: "Reservations",
                column: "BookingId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BookingOperations_Status_NextAttemptUtc",
                schema: "reservation",
                table: "BookingOperations",
                columns: new[] { "Status", "NextAttemptUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_BookingOperations_UserId_Key",
                schema: "reservation",
                table: "BookingOperations",
                columns: new[] { "UserId", "Key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BookingOperations",
                schema: "reservation");

            migrationBuilder.DropIndex(
                name: "IX_Reservations_BookingId",
                schema: "reservation",
                table: "Reservations");

            migrationBuilder.DropColumn(
                name: "BookingId",
                schema: "reservation",
                table: "Reservations");

            migrationBuilder.DropColumn(
                name: "HoldId",
                schema: "reservation",
                table: "Reservations");
        }
    }
}
