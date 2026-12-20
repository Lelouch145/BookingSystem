using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BookingSystem.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddDuplicatePaymentRowVersionAndUniqueCheckoutSessionId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "StripeCheckOutSessionId",
                table: "PaymentModell",
                type: "nvarchar(450)",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)",
                oldNullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "DuplicatePayments",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.CreateIndex(
                name: "IX_PaymentModell_StripeCheckOutSessionId",
                table: "PaymentModell",
                column: "StripeCheckOutSessionId",
                unique: true,
                filter: "[StripeCheckOutSessionId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PaymentModell_StripeCheckOutSessionId",
                table: "PaymentModell");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "DuplicatePayments");

            migrationBuilder.AlterColumn<string>(
                name: "StripeCheckOutSessionId",
                table: "PaymentModell",
                type: "nvarchar(max)",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(450)",
                oldNullable: true);
        }
    }
}
