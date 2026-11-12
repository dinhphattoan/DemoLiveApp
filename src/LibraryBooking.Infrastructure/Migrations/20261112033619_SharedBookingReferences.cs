using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LibraryBooking.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class SharedBookingReferences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_bookings_reference_number",
                table: "bookings");

            migrationBuilder.CreateIndex(
                name: "ix_bookings_reference_number_book_id",
                table: "bookings",
                columns: new[] { "reference_number", "book_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_bookings_reference_number_book_id",
                table: "bookings");

            migrationBuilder.CreateIndex(
                name: "ix_bookings_reference_number",
                table: "bookings",
                column: "reference_number",
                unique: true);
        }
    }
}
