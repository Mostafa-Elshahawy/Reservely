using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Reservely.Reservation.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ReliableMessaging : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReservationInboxMessages",
                schema: "reservation",
                columns: table => new
                {
                    ConsumerName = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PayloadHash = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: false),
                    ProcessedUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReservationInboxMessages", x => new { x.ConsumerName, x.MessageId });
                });

            migrationBuilder.CreateTable(
                name: "ReservationOutboxMessages",
                schema: "reservation",
                columns: table => new
                {
                    MessageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    AggregateType = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    AggregateId = table.Column<int>(type: "int", nullable: false),
                    AggregateRevision = table.Column<long>(type: "bigint", nullable: false),
                    Route = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    Payload = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    NextAttemptUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    LeaseToken = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LeaseUntilUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    PublishedUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReservationOutboxMessages", x => x.MessageId);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReservationOutboxMessages_AggregateType_AggregateId_AggregateRevision_EventType",
                schema: "reservation",
                table: "ReservationOutboxMessages",
                columns: new[] { "AggregateType", "AggregateId", "AggregateRevision", "EventType" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReservationOutboxMessages_NextAttemptUtc_MessageId",
                schema: "reservation",
                table: "ReservationOutboxMessages",
                columns: new[] { "NextAttemptUtc", "MessageId" },
                filter: "[PublishedUtc] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReservationInboxMessages",
                schema: "reservation");

            migrationBuilder.DropTable(
                name: "ReservationOutboxMessages",
                schema: "reservation");
        }
    }
}
