using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FileSentinel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class Session11Features : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ConfidenceDataJson",
                table: "ProcessedFiles",
                type: "TEXT",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.AddColumn<Guid>(
                name: "DuplicateOfId",
                table: "ProcessedFiles",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "DuplicateSimilarity",
                table: "ProcessedFiles",
                type: "REAL",
                nullable: false,
                defaultValue: 0.0);

            migrationBuilder.AddColumn<bool>(
                name: "IsDuplicate",
                table: "ProcessedFiles",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "RelatedDocumentsJson",
                table: "ProcessedFiles",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.CreateIndex(
                name: "IX_ProcessedFiles_IsDuplicate",
                table: "ProcessedFiles",
                column: "IsDuplicate");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ProcessedFiles_IsDuplicate",
                table: "ProcessedFiles");

            migrationBuilder.DropColumn(
                name: "ConfidenceDataJson",
                table: "ProcessedFiles");

            migrationBuilder.DropColumn(
                name: "DuplicateOfId",
                table: "ProcessedFiles");

            migrationBuilder.DropColumn(
                name: "DuplicateSimilarity",
                table: "ProcessedFiles");

            migrationBuilder.DropColumn(
                name: "IsDuplicate",
                table: "ProcessedFiles");

            migrationBuilder.DropColumn(
                name: "RelatedDocumentsJson",
                table: "ProcessedFiles");
        }
    }
}
