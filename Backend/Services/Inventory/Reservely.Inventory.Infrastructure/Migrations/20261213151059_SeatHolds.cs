using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Reservely.Inventory.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SeatHolds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM [inventory].[FlightClasses] WHERE AvailableSeats <> TotalSeats)
                    THROW 51001, 'Existing allocations require a fresh Stage 4 database.', 1;
                """);

            migrationBuilder.DropIndex(
                name: "IX_FlightClasses_FlightId",
                schema: "inventory",
                table: "FlightClasses");

            migrationBuilder.AddColumn<bool>(
                name: "IsDeleted",
                schema: "inventory",
                table: "Flights",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "SeatHolds",
                schema: "inventory",
                columns: table => new
                {
                    ReservationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    HoldId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FlightId = table.Column<int>(type: "int", nullable: false),
                    Cabin = table.Column<int>(type: "int", nullable: false),
                    SeatCount = table.Column<int>(type: "int", nullable: false),
                    ExpectedPrice = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    AcceptBeforeUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    Rejection = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    SnapshotJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ReleaseReason = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeatHolds", x => x.ReservationId);
                    table.CheckConstraint("CK_Hold_Quantity", "[SeatCount] > 0");
                });

            migrationBuilder.CreateIndex(
                name: "IX_FlightClasses_FlightId_ClassType",
                schema: "inventory",
                table: "FlightClasses",
                columns: new[] { "FlightId", "ClassType" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Class_Capacity",
                schema: "inventory",
                table: "FlightClasses",
                sql: "[AvailableSeats] >= 0 AND [AvailableSeats] <= [TotalSeats]");

            migrationBuilder.CreateIndex(
                name: "IX_SeatHolds_FlightId_State",
                schema: "inventory",
                table: "SeatHolds",
                columns: new[] { "FlightId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_SeatHolds_HoldId",
                schema: "inventory",
                table: "SeatHolds",
                column: "HoldId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SeatHolds_State_ExpiresAtUtc_ReservationId",
                schema: "inventory",
                table: "SeatHolds",
                columns: new[] { "State", "ExpiresAtUtc", "ReservationId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SeatHolds",
                schema: "inventory");

            migrationBuilder.DropIndex(
                name: "IX_FlightClasses_FlightId_ClassType",
                schema: "inventory",
                table: "FlightClasses");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Class_Capacity",
                schema: "inventory",
                table: "FlightClasses");

            migrationBuilder.DropColumn(
                name: "IsDeleted",
                schema: "inventory",
                table: "Flights");

            migrationBuilder.CreateIndex(
                name: "IX_FlightClasses_FlightId",
                schema: "inventory",
                table: "FlightClasses",
                column: "FlightId");
        }
    }
}
