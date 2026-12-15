using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BookingSystem.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddDuplicatePayment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "DuplicatePayments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PaymentId = table.Column<int>(type: "int", nullable: false),
                    StripeCheckOutSessionId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    StripePaymentIntentId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    StripeRefundId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DuplicatePayments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DuplicatePayments_PaymentModell_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "PaymentModell",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DuplicatePayments_PaymentId",
                table: "DuplicatePayments",
                column: "PaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_DuplicatePayments_StripeCheckOutSessionId",
                table: "DuplicatePayments",
                column: "StripeCheckOutSessionId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DuplicatePayments");
        }
    }
}
