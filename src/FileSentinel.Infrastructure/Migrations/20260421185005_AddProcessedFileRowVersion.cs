using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FileSentinel.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddProcessedFileRowVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "RowVersion",
                table: "ProcessedFiles",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "ProcessedFiles");
        }
    }
}
