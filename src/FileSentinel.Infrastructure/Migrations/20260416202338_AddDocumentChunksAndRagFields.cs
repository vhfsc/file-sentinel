using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FileSentinel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDocumentChunksAndRagFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExtractedCurrency",
                table: "ProcessedFiles",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ExtractedTotalAmount",
                table: "ProcessedFiles",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "InternalSearchMetadataJson",
                table: "ProcessedFiles",
                type: "TEXT",
                nullable: false,
                defaultValue: "{}");

            migrationBuilder.CreateTable(
                name: "DocumentChunks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ParentFileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ParentChunkId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ChunkIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    ChunkType = table.Column<int>(type: "INTEGER", nullable: false),
                    Content = table.Column<string>(type: "TEXT", nullable: false),
                    MetadataJson = table.Column<string>(type: "TEXT", nullable: false),
                    TokenEstimate = table.Column<int>(type: "INTEGER", nullable: false),
                    IsEmbedded = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentChunks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentChunks_DocumentChunks_ParentChunkId",
                        column: x => x.ParentChunkId,
                        principalTable: "DocumentChunks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DocumentChunks_ProcessedFiles_ParentFileId",
                        column: x => x.ParentFileId,
                        principalTable: "ProcessedFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DocumentChunks_ChunkType",
                table: "DocumentChunks",
                column: "ChunkType");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentChunks_IsEmbedded",
                table: "DocumentChunks",
                column: "IsEmbedded");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentChunks_ParentChunkId",
                table: "DocumentChunks",
                column: "ParentChunkId");

            migrationBuilder.CreateIndex(
                name: "IX_DocumentChunks_ParentFileId",
                table: "DocumentChunks",
                column: "ParentFileId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DocumentChunks");

            migrationBuilder.DropColumn(
                name: "ExtractedCurrency",
                table: "ProcessedFiles");

            migrationBuilder.DropColumn(
                name: "ExtractedTotalAmount",
                table: "ProcessedFiles");

            migrationBuilder.DropColumn(
                name: "InternalSearchMetadataJson",
                table: "ProcessedFiles");
        }
    }
}
