using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ClinicApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPaymentConfirmationLeases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateSequence(
                name: "PaymentConfirmationFencingTokenSequence");

            migrationBuilder.AddColumn<int>(
                name: "ConfirmationAttempts",
                table: "Payments",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "ConfirmationLeaseOwner",
                table: "Payments",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ConfirmationLeaseToken",
                table: "Payments",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ConfirmationLeaseUntilUtc",
                table: "Payments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ConfirmationNextAttemptAtUtc",
                table: "Payments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Payments_ConfirmationPending",
                table: "Payments",
                columns: new[] { "Status", "ConfirmationNextAttemptAtUtc", "ConfirmationLeaseUntilUtc" },
                filter: "\"Status\" = 'pending' AND \"ProviderSessionId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Payments_ConfirmationPending",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "ConfirmationAttempts",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "ConfirmationLeaseOwner",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "ConfirmationLeaseToken",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "ConfirmationLeaseUntilUtc",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "ConfirmationNextAttemptAtUtc",
                table: "Payments");

            migrationBuilder.DropSequence(
                name: "PaymentConfirmationFencingTokenSequence");
        }
    }
}
