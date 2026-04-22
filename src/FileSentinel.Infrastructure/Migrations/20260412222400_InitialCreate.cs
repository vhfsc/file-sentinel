using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FileSentinel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProcessedFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    OriginalFileName = table.Column<string>(type: "TEXT", nullable: false),
                    OriginalFilePath = table.Column<string>(type: "TEXT", nullable: false),
                    StoredFilePath = table.Column<string>(type: "TEXT", nullable: true),
                    FileCategory = table.Column<int>(type: "INTEGER", nullable: false),
                    DocumentType = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    PrimaryTag = table.Column<string>(type: "TEXT", nullable: false),
                    ClassificationConfidence = table.Column<double>(type: "REAL", nullable: false),
                    Summary = table.Column<string>(type: "TEXT", nullable: false),
                    FullExtraction = table.Column<string>(type: "TEXT", nullable: false),
                    StructuredDataJson = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "{}"),
                    FileSizeBytes = table.Column<long>(type: "INTEGER", nullable: false),
                    FileHash = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    ErrorMessage = table.Column<string>(type: "TEXT", nullable: true),
                    DetectedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ProcessedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ProcessingDuration = table.Column<TimeSpan>(type: "TEXT", nullable: true),
                    LlmProvider = table.Column<string>(type: "TEXT", nullable: false),
                    LlmModel = table.Column<string>(type: "TEXT", nullable: false),
                    CorrectionCount = table.Column<int>(type: "INTEGER", nullable: false),
                    CorrectionNotes = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessedFiles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ProcessingJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProcessedFileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    StepName = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    CompletedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ErrorMessage = table.Column<string>(type: "TEXT", nullable: true),
                    RetryCount = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProcessingJobs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ClassificationCorrections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProcessedFileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OriginalType = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CorrectedType = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Notes = table.Column<string>(type: "TEXT", nullable: true),
                    CorrectedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClassificationCorrections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ClassificationCorrections_ProcessedFiles_ProcessedFileId",
                        column: x => x.ProcessedFileId,
                        principalTable: "ProcessedFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FileTags",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProcessedFileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Source = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FileTags", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FileTags_ProcessedFiles_ProcessedFileId",
                        column: x => x.ProcessedFileId,
                        principalTable: "ProcessedFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ClassificationCorrections_CorrectedType",
                table: "ClassificationCorrections",
                column: "CorrectedType");

            migrationBuilder.CreateIndex(
                name: "IX_ClassificationCorrections_ProcessedFileId",
                table: "ClassificationCorrections",
                column: "ProcessedFileId");

            migrationBuilder.CreateIndex(
                name: "IX_FileTags_Name",
                table: "FileTags",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_FileTags_ProcessedFileId_Name",
                table: "FileTags",
                columns: new[] { "ProcessedFileId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProcessedFiles_DetectedAt",
                table: "ProcessedFiles",
                column: "DetectedAt");

            migrationBuilder.CreateIndex(
                name: "IX_ProcessedFiles_DocumentType",
                table: "ProcessedFiles",
                column: "DocumentType");

            migrationBuilder.CreateIndex(
                name: "IX_ProcessedFiles_FileHash",
                table: "ProcessedFiles",
                column: "FileHash");

            migrationBuilder.CreateIndex(
                name: "IX_ProcessedFiles_OriginalFilePath",
                table: "ProcessedFiles",
                column: "OriginalFilePath");

            migrationBuilder.CreateIndex(
                name: "IX_ProcessedFiles_Status",
                table: "ProcessedFiles",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_ProcessingJobs_ProcessedFileId",
                table: "ProcessingJobs",
                column: "ProcessedFileId");

            migrationBuilder.CreateIndex(
                name: "IX_ProcessingJobs_Status",
                table: "ProcessingJobs",
                column: "Status");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ClassificationCorrections");

            migrationBuilder.DropTable(
                name: "FileTags");

            migrationBuilder.DropTable(
                name: "ProcessingJobs");

            migrationBuilder.DropTable(
                name: "ProcessedFiles");
        }
    }
}
