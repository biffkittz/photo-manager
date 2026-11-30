using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PhotoManager.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddDownloadReservations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "download_reservations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    download_id = table.Column<Guid>(type: "uuid", nullable: false),
                    photos = table.Column<int>(type: "integer", nullable: false),
                    reserved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_download_reservations", x => x.id);
                    table.CheckConstraint("ck_download_reservations_photos", "photos > 0");
                    table.ForeignKey(
                        name: "fk_download_reservations_downloads_download_id",
                        column: x => x.download_id,
                        principalTable: "prepared_downloads",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_download_reservations_download_id",
                table: "download_reservations",
                column: "download_id");

            migrationBuilder.CreateIndex(
                name: "ix_download_reservations_reserved_at",
                table: "download_reservations",
                column: "reserved_at");

            // Downloads prepared in the 24 hours before this release still count toward the daily limit, so the release
            // does not start a fresh day. Only rows that can be real are carried over (prepared in the past, with photos):
            // the web tier creates these rows and could have written any values.
            migrationBuilder.Sql(
                """
                INSERT INTO download_reservations (id, download_id, photos, reserved_at)
                SELECT gen_random_uuid(), id, cardinality(photo_ids) - skipped_count, prepared_at
                FROM prepared_downloads
                WHERE prepared_at > now() - interval '1 day' AND prepared_at <= now()
                  AND cardinality(photo_ids) - skipped_count > 0;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "download_reservations");
        }
    }
}
