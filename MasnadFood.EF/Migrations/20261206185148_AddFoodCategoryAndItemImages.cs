using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MasnadFood.EF.Migrations
{
    /// <inheritdoc />
    public partial class AddFoodCategoryAndItemImages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ImagePath",
                table: "FoodItems",
                type: "nvarchar(260)",
                maxLength: 260,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImagePath",
                table: "FoodCategories",
                type: "nvarchar(260)",
                maxLength: 260,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ImagePath",
                table: "FoodItems");

            migrationBuilder.DropColumn(
                name: "ImagePath",
                table: "FoodCategories");
        }
    }
}
