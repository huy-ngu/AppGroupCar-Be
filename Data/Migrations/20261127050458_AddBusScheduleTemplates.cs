using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AppGroupCar.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBusScheduleTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BusShowtimes_CompanyVehicleId_DepartureDate_DepartureTime",
                table: "BusShowtimes");

            migrationBuilder.AddColumn<Guid>(
                name: "ScheduleTemplateId",
                table: "BusShowtimes",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BusScheduleTemplates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    RouteId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyVehicleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyDriverId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DepartureTime = table.Column<TimeOnly>(type: "time", nullable: false),
                    Price = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    DaysOfWeekMask = table.Column<int>(type: "int", nullable: false),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    EffectiveTo = table.Column<DateOnly>(type: "date", nullable: true),
                    AdvanceBookingDays = table.Column<int>(type: "int", nullable: false, defaultValue: 14),
                    ExcludedDatesJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    LastGeneratedThroughDate = table.Column<DateOnly>(type: "date", nullable: true),
                    LastGeneratedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastUpdateAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeleteAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BusScheduleTemplates", x => x.Id);
                    table.CheckConstraint("CK_BusScheduleTemplate_AdvanceBookingDays_Range", "[AdvanceBookingDays] >= 1 AND [AdvanceBookingDays] <= 60");
                    table.CheckConstraint("CK_BusScheduleTemplate_DaysOfWeekMask_Range", "[DaysOfWeekMask] >= 1 AND [DaysOfWeekMask] <= 127");
                    table.CheckConstraint("CK_BusScheduleTemplate_Price_Positive", "[Price] > 0");
                    table.ForeignKey(
                        name: "FK_BusScheduleTemplates_BusRoutes_RouteId",
                        column: x => x.RouteId,
                        principalTable: "BusRoutes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BusScheduleTemplates_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_BusScheduleTemplates_CompanyDrivers_CompanyDriverId",
                        column: x => x.CompanyDriverId,
                        principalTable: "CompanyDrivers",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_BusScheduleTemplates_CompanyVehicles_CompanyVehicleId",
                        column: x => x.CompanyVehicleId,
                        principalTable: "CompanyVehicles",
                        principalColumn: "CompanyVehicleId",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BusShowtimes_CompanyVehicleId_DepartureDate_DepartureTime",
                table: "BusShowtimes",
                columns: new[] { "CompanyVehicleId", "DepartureDate", "DepartureTime" },
                unique: true,
                filter: "[DeleteAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_BusShowtimes_ScheduleTemplateId",
                table: "BusShowtimes",
                column: "ScheduleTemplateId");

            migrationBuilder.CreateIndex(
                name: "IX_BusScheduleTemplates_CompanyDriverId",
                table: "BusScheduleTemplates",
                column: "CompanyDriverId");

            migrationBuilder.CreateIndex(
                name: "IX_BusScheduleTemplates_CompanyId_IsActive",
                table: "BusScheduleTemplates",
                columns: new[] { "CompanyId", "IsActive" });

            migrationBuilder.CreateIndex(
                name: "IX_BusScheduleTemplates_CompanyVehicleId",
                table: "BusScheduleTemplates",
                column: "CompanyVehicleId");

            migrationBuilder.CreateIndex(
                name: "IX_BusScheduleTemplates_IsActive",
                table: "BusScheduleTemplates",
                column: "IsActive");

            migrationBuilder.CreateIndex(
                name: "IX_BusScheduleTemplates_RouteId",
                table: "BusScheduleTemplates",
                column: "RouteId");

            migrationBuilder.AddForeignKey(
                name: "FK_BusShowtimes_BusScheduleTemplates_ScheduleTemplateId",
                table: "BusShowtimes",
                column: "ScheduleTemplateId",
                principalTable: "BusScheduleTemplates",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_BusShowtimes_BusScheduleTemplates_ScheduleTemplateId",
                table: "BusShowtimes");

            migrationBuilder.DropTable(
                name: "BusScheduleTemplates");

            migrationBuilder.DropIndex(
                name: "IX_BusShowtimes_CompanyVehicleId_DepartureDate_DepartureTime",
                table: "BusShowtimes");

            migrationBuilder.DropIndex(
                name: "IX_BusShowtimes_ScheduleTemplateId",
                table: "BusShowtimes");

            migrationBuilder.DropColumn(
                name: "ScheduleTemplateId",
                table: "BusShowtimes");

            migrationBuilder.CreateIndex(
                name: "IX_BusShowtimes_CompanyVehicleId_DepartureDate_DepartureTime",
                table: "BusShowtimes",
                columns: new[] { "CompanyVehicleId", "DepartureDate", "DepartureTime" },
                unique: true);
        }
    }
}
