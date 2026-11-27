using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AppGroupCar.Data.Migrations
{
    /// <inheritdoc />
    public partial class UpgradeWalletEscrowAndSePay : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Wallets_UserId",
                table: "Wallets");

            migrationBuilder.AddColumn<string>(
                name: "BankCode",
                table: "Withdrawals",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTime>(
                name: "ProcessedAt",
                table: "Withdrawals",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ProcessedBy",
                table: "Withdrawals",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RejectReason",
                table: "Withdrawals",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TransferReference",
                table: "Withdrawals",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "UserId",
                table: "Wallets",
                type: "uniqueidentifier",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier");

            migrationBuilder.AddColumn<Guid>(
                name: "CompanyId",
                table: "Wallets",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "FrozenBalance",
                table: "Wallets",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "OwnerType",
                table: "Wallets",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "Wallets",
                type: "rowversion",
                rowVersion: true,
                nullable: false,
                defaultValue: new byte[0]);

            migrationBuilder.AddColumn<DateTime>(
                name: "ExpiredAt",
                table: "Payments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OrderType",
                table: "Payments",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateTime>(
                name: "PaidAt",
                table: "Payments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PayerUserId",
                table: "Payments",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<decimal>(
                name: "QrAmount",
                table: "Payments",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "WalletPaidAmount",
                table: "Payments",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "ActualReceivedAmount",
                table: "Deposits",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PaidAt",
                table: "Deposits",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PaymentId",
                table: "Deposits",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Purpose",
                table: "Deposits",
                type: "int",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateTable(
                name: "EscrowHolds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OrderType = table.Column<int>(type: "int", nullable: false),
                    OrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PayerWalletId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PayeeWalletId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GrossAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    PlatformFeeRate = table.Column<decimal>(type: "decimal(5,4)", nullable: false),
                    PlatformFeeAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    PayeeNetAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    RefundedAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    ReleasedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastUpdateAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeleteAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EscrowHolds", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EscrowHolds_Payments_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "Payments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EscrowHolds_Wallets_PayeeWalletId",
                        column: x => x.PayeeWalletId,
                        principalTable: "Wallets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EscrowHolds_Wallets_PayerWalletId",
                        column: x => x.PayerWalletId,
                        principalTable: "Wallets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SePayWebhookLogs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SePayTransactionId = table.Column<long>(type: "bigint", nullable: false),
                    Gateway = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    TransactionDate = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    AccountNumber = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    TransferType = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    TransferAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    Content = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    MatchedCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    ReferenceCode = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    RawPayload = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ProcessStatus = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ProcessNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastUpdateAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeleteAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SePayWebhookLogs", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Wallets_CompanyId",
                table: "Wallets",
                column: "CompanyId",
                unique: true,
                filter: "[CompanyId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Wallets_Platform_Singleton",
                table: "Wallets",
                column: "OwnerType",
                unique: true,
                filter: "[OwnerType] = 3");

            migrationBuilder.CreateIndex(
                name: "IX_Wallets_UserId",
                table: "Wallets",
                column: "UserId",
                unique: true,
                filter: "[UserId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Wallet_FrozenBalance_NonNegative",
                table: "Wallets",
                sql: "[FrozenBalance] >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_Payments_OrderType_BookingId",
                table: "Payments",
                columns: new[] { "OrderType", "BookingId" });

            migrationBuilder.CreateIndex(
                name: "IX_Deposits_PaymentId",
                table: "Deposits",
                column: "PaymentId");

            migrationBuilder.CreateIndex(
                name: "IX_EscrowHolds_OrderType_OrderId",
                table: "EscrowHolds",
                columns: new[] { "OrderType", "OrderId" });

            migrationBuilder.CreateIndex(
                name: "IX_EscrowHolds_PayeeWalletId",
                table: "EscrowHolds",
                column: "PayeeWalletId");

            migrationBuilder.CreateIndex(
                name: "IX_EscrowHolds_PayerWalletId",
                table: "EscrowHolds",
                column: "PayerWalletId");

            migrationBuilder.CreateIndex(
                name: "IX_EscrowHolds_PaymentId",
                table: "EscrowHolds",
                column: "PaymentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SePayWebhookLogs_MatchedCode",
                table: "SePayWebhookLogs",
                column: "MatchedCode");

            migrationBuilder.CreateIndex(
                name: "IX_SePayWebhookLogs_SePayTransactionId",
                table: "SePayWebhookLogs",
                column: "SePayTransactionId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Wallets_Companies_CompanyId",
                table: "Wallets",
                column: "CompanyId",
                principalTable: "Companies",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Wallets_Companies_CompanyId",
                table: "Wallets");

            migrationBuilder.DropTable(
                name: "EscrowHolds");

            migrationBuilder.DropTable(
                name: "SePayWebhookLogs");

            migrationBuilder.DropIndex(
                name: "IX_Wallets_CompanyId",
                table: "Wallets");

            migrationBuilder.DropIndex(
                name: "IX_Wallets_Platform_Singleton",
                table: "Wallets");

            migrationBuilder.DropIndex(
                name: "IX_Wallets_UserId",
                table: "Wallets");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Wallet_FrozenBalance_NonNegative",
                table: "Wallets");

            migrationBuilder.DropIndex(
                name: "IX_Payments_OrderType_BookingId",
                table: "Payments");

            migrationBuilder.DropIndex(
                name: "IX_Deposits_PaymentId",
                table: "Deposits");

            migrationBuilder.DropColumn(
                name: "BankCode",
                table: "Withdrawals");

            migrationBuilder.DropColumn(
                name: "ProcessedAt",
                table: "Withdrawals");

            migrationBuilder.DropColumn(
                name: "ProcessedBy",
                table: "Withdrawals");

            migrationBuilder.DropColumn(
                name: "RejectReason",
                table: "Withdrawals");

            migrationBuilder.DropColumn(
                name: "TransferReference",
                table: "Withdrawals");

            migrationBuilder.DropColumn(
                name: "CompanyId",
                table: "Wallets");

            migrationBuilder.DropColumn(
                name: "FrozenBalance",
                table: "Wallets");

            migrationBuilder.DropColumn(
                name: "OwnerType",
                table: "Wallets");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "Wallets");

            migrationBuilder.DropColumn(
                name: "ExpiredAt",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "OrderType",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "PaidAt",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "PayerUserId",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "QrAmount",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "WalletPaidAmount",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "ActualReceivedAmount",
                table: "Deposits");

            migrationBuilder.DropColumn(
                name: "PaidAt",
                table: "Deposits");

            migrationBuilder.DropColumn(
                name: "PaymentId",
                table: "Deposits");

            migrationBuilder.DropColumn(
                name: "Purpose",
                table: "Deposits");

            migrationBuilder.AlterColumn<Guid>(
                name: "UserId",
                table: "Wallets",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Wallets_UserId",
                table: "Wallets",
                column: "UserId",
                unique: true);
        }
    }
}
