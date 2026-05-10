using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FileSentinel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddWolverineSagaState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SagaStates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    FilePath = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: false),
                    FileName = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                    FileHash = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false, defaultValue: ""),
                    ForceReprocess = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    FileCategory = table.Column<int>(type: "INTEGER", nullable: false),
                    MimeType = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false, defaultValue: ""),
                    ExtractedText = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    DocumentType = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: "Unknown"),
                    ClassificationConfidence = table.Column<double>(type: "REAL", nullable: false),
                    SkillName = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false, defaultValue: ""),
                    StructuredDataJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "{}"),
                    ConfidenceDataJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "{}"),
                    Summary = table.Column<string>(type: "TEXT", nullable: false, defaultValue: ""),
                    TagsJson = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    ErrorMessage = table.Column<string>(type: "TEXT", nullable: true),
                    FailedStep = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ProcessedFileId = table.Column<Guid>(type: "TEXT", nullable: true),
                    DetectedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CompletedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    RetryCount = table.Column<int>(type: "INTEGER", nullable: false),
                    StepTimingsJson = table.Column<string>(type: "TEXT", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SagaStates", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SagaStates_DetectedAt",
                table: "SagaStates",
                column: "DetectedAt");

            migrationBuilder.CreateIndex(
                name: "IX_SagaStates_FilePath",
                table: "SagaStates",
                column: "FilePath");

            migrationBuilder.CreateIndex(
                name: "IX_SagaStates_Status",
                table: "SagaStates",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SagaStates");
        }
    }
}
