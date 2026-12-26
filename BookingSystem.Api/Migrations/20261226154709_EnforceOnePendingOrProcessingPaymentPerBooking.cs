using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BookingSystem.Api.Migrations
{
    /// <inheritdoc />
    public partial class EnforceOnePendingOrProcessingPaymentPerBooking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PaymentModell_BookingId",
                table: "PaymentModell");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentModell_BookingId",
                table: "PaymentModell",
                column: "BookingId",
                unique: true,
                filter: "[Status] IN (0, 6)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PaymentModell_BookingId",
                table: "PaymentModell");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentModell_BookingId",
                table: "PaymentModell",
                column: "BookingId",
                unique: true,
                filter: "[Status] = 0");
        }
    }
}
