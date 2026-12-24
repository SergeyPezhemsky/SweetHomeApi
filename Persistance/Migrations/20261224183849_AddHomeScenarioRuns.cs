using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Persistance.Migrations
{
    /// <inheritdoc />
    public partial class AddHomeScenarioRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Legacy installations created the scenarios table outside EF migrations at startup.
            migrationBuilder.Sql("""
                CREATE TABLE IF NOT EXISTS "SmartHomeScenarios" (
                    "Id" text NOT NULL,
                    "Name" text NOT NULL,
                    "Icon" text NOT NULL,
                    "ActionsJson" text NOT NULL,
                    "CreatedAt" timestamp with time zone NOT NULL,
                    "UpdatedAt" timestamp with time zone NOT NULL,
                    "UserId" text NOT NULL,
                    CONSTRAINT "PK_SmartHomeScenarios" PRIMARY KEY ("Id"),
                    CONSTRAINT "FK_SmartHomeScenarios_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
                );

                CREATE INDEX IF NOT EXISTS "IX_SmartHomeScenarios_UserId"
                    ON "SmartHomeScenarios" ("UserId");
                """);

            migrationBuilder.AddColumn<bool>(
                name: "Pinned",
                table: "SmartHomeScenarios",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "SmartHomeScenarioRuns",
                columns: table => new
                {
                    Id = table.Column<string>(type: "text", nullable: false),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    ScenarioId = table.Column<string>(type: "text", nullable: true),
                    Name = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StepsJson = table.Column<string>(type: "text", nullable: false),
                    Error = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SmartHomeScenarioRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SmartHomeScenarioRuns_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SmartHomeScenarioRuns_UserId_StartedAt",
                table: "SmartHomeScenarioRuns",
                columns: new[] { "UserId", "StartedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SmartHomeScenarioRuns");

            migrationBuilder.DropColumn(
                name: "Pinned",
                table: "SmartHomeScenarios");
        }
    }
}
