using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Jellyfin.Plugin.MediathekViewDL.Data.Migrations
{
    /// <inheritdoc />
    public partial class SplitHistoryIntoEpisodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Episodes",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SubscriptionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    GroupKey = table.Column<string>(type: "TEXT", nullable: true),
                    GroupKeyOrigin = table.Column<string>(type: "TEXT", nullable: true),
                    Kind = table.Column<string>(type: "TEXT", nullable: true),
                    PartNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    SeriesName = table.Column<string>(type: "TEXT", nullable: true),
                    Title = table.Column<string>(type: "TEXT", nullable: true),
                    SeasonNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    EpisodeNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    AbsoluteEpisodeNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    BroadcastAt = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Episodes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Versions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EpisodeId = table.Column<int>(type: "INTEGER", nullable: false),
                    ItemId = table.Column<string>(type: "TEXT", nullable: true),
                    Language = table.Column<string>(type: "TEXT", nullable: true),
                    HasAudiodescription = table.Column<bool>(type: "INTEGER", nullable: true),
                    HasSignLanguage = table.Column<bool>(type: "INTEGER", nullable: true),
                    HasClearLanguage = table.Column<bool>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Versions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Versions_Episodes_EpisodeId",
                        column: x => x.EpisodeId,
                        principalTable: "Episodes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Files",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    VersionId = table.Column<int>(type: "INTEGER", nullable: false),
                    Origin = table.Column<string>(type: "TEXT", nullable: false),
                    Path = table.Column<string>(type: "TEXT", nullable: true),
                    Type = table.Column<string>(type: "TEXT", nullable: true),
                    Url = table.Column<string>(type: "TEXT", nullable: true),
                    UrlHash = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Files", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Files_Versions_VersionId",
                        column: x => x.VersionId,
                        principalTable: "Versions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Episodes_SubscriptionId_GroupKey",
                table: "Episodes",
                columns: new[] { "SubscriptionId", "GroupKey" });

            migrationBuilder.CreateIndex(
                name: "IX_Files_CreatedAt",
                table: "Files",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_Files_Path",
                table: "Files",
                column: "Path");

            migrationBuilder.CreateIndex(
                name: "IX_Files_UrlHash",
                table: "Files",
                column: "UrlHash");

            migrationBuilder.CreateIndex(
                name: "IX_Files_VersionId",
                table: "Files",
                column: "VersionId");

            migrationBuilder.CreateIndex(
                name: "IX_Versions_EpisodeId",
                table: "Versions",
                column: "EpisodeId");

            migrationBuilder.CreateIndex(
                name: "IX_Versions_ItemId",
                table: "Versions",
                column: "ItemId");

            TakeOverHistory(migrationBuilder);

            migrationBuilder.DropTable(
                name: "DownloadHistory");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Files");

            migrationBuilder.DropTable(
                name: "Versions");

            migrationBuilder.DropTable(
                name: "Episodes");

            migrationBuilder.CreateTable(
                name: "DownloadHistory",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    DownloadPath = table.Column<string>(type: "TEXT", nullable: false),
                    ItemId = table.Column<string>(type: "TEXT", nullable: false),
                    Language = table.Column<string>(type: "TEXT", maxLength: 3, nullable: false),
                    SubscriptionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Timestamp = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    VideoUrl = table.Column<string>(type: "TEXT", nullable: false),
                    VideoUrlHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DownloadHistory", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_DownloadHistory_SubscriptionId",
                table: "DownloadHistory",
                column: "SubscriptionId");

            migrationBuilder.CreateIndex(
                name: "IX_DownloadHistory_VideoUrlHash",
                table: "DownloadHistory",
                column: "VideoUrlHash");
        }

        /// <summary>
        /// The old table had one row per file. Rows of the same entry become one version, and versions with the same number
        /// of arte become one episode. Nothing else says which rows belong together, so all others are an episode of their own.
        /// </summary>
        private static void TakeOverHistory(MigrationBuilder migrationBuilder)
        {
            // Arte's number of the programme is the name of the video: ".../136819-000-A.m3u8" or ".../129848-012-A_EQ_0_VA-STA_1.mp4".
            // The subtitles have other addresses, so it counts for all rows of the entry.
            const string Programme = "'[0-9][0-9][0-9][0-9][0-9][0-9]-[0-9][0-9][0-9]-A'";
            migrationBuilder.Sql($"""
                CREATE TEMP TABLE "OldEntries" AS
                SELECT *, MAX("ArteNumber") OVER (PARTITION BY "SubscriptionId", "ItemKey") AS "ArteProgramme"
                FROM (
                    SELECT *,
                           CASE WHEN "Timestamp" LIKE '%+00:00' THEN substr("Timestamp", 1, length("Timestamp") - 6) ELSE strftime('%Y-%m-%d %H:%M:%f', "Timestamp") END AS "Time",
                           CASE WHEN "ItemId" = '' THEN 'row ' || "Id" ELSE 'entry ' || "ItemId" END AS "ItemKey",
                           CASE WHEN "VideoUrl" NOT LIKE '%arte%' THEN NULL
                                WHEN substr("VideoUrl", instr("VideoUrl", '-A.m3u8') - 10, 12) GLOB {Programme} THEN substr("VideoUrl", instr("VideoUrl", '-A.m3u8') - 10, 12)
                                WHEN substr("VideoUrl", instr("VideoUrl", '-A_') - 10, 12) GLOB {Programme} THEN substr("VideoUrl", instr("VideoUrl", '-A_') - 10, 12) END AS "ArteNumber"
                    FROM "DownloadHistory");
                """);

            // The ID of an episode or version is the lowest one of its rows.
            migrationBuilder.Sql("""
                CREATE TEMP TABLE "OldHistory" AS
                SELECT *,
                       MIN("Id") OVER (PARTITION BY "SubscriptionId", COALESCE("ArteProgramme", "ItemKey")) AS "EpisodeId",
                       MIN("Id") OVER (PARTITION BY "SubscriptionId", "ItemKey") AS "VersionId",
                       FIRST_VALUE("Title") OVER (PARTITION BY "SubscriptionId", COALESCE("ArteProgramme", "ItemKey") ORDER BY "Title" = '', "Language" <> 'deu', "Id") AS "EpisodeTitle"
                FROM "OldEntries";
                """);

            migrationBuilder.Sql("""
                INSERT INTO "Episodes" ("Id", "SubscriptionId", "GroupKey", "GroupKeyOrigin", "Title")
                SELECT "EpisodeId",
                       NULLIF("SubscriptionId", '00000000-0000-0000-0000-000000000000'),
                       "ArteProgramme",
                       CASE WHEN "ArteProgramme" IS NOT NULL THEN 'Arte' END,
                       NULLIF("EpisodeTitle", '')
                FROM "OldHistory"
                WHERE "Id" = "EpisodeId";
                """);

            migrationBuilder.Sql("""
                INSERT INTO "Versions" ("Id", "EpisodeId", "ItemId", "Language")
                SELECT "VersionId", "EpisodeId", NULLIF("ItemId", ''), MAX(NULLIF("Language", ''))
                FROM "OldHistory"
                GROUP BY "VersionId", "EpisodeId", "ItemId";
                """);

            // A file that was found in the library has no address. Earlier versions added it again and again, there the first
            // row is the right one. A file that was downloaded once more counts from the last time.
            migrationBuilder.Sql("""
                INSERT INTO "Files" ("Id", "VersionId", "Origin", "Path", "Type", "Url", "UrlHash", "CreatedAt")
                SELECT "Id",
                       "VersionId",
                       CASE WHEN "DownloadPath" = '' THEN 'Replaced' WHEN "VideoUrl" = '' THEN 'Library' ELSE 'Downloaded' END,
                       NULLIF("DownloadPath", ''),
                       CASE WHEN "DownloadPath" = '' THEN NULL
                            WHEN "DownloadPath" LIKE '%.mka' THEN 'Audio'
                            WHEN "DownloadPath" LIKE '%.strm' THEN 'Strm'
                            WHEN "DownloadPath" LIKE '%.vtt' OR "DownloadPath" LIKE '%.ttml' OR "DownloadPath" LIKE '%.srt' THEN 'Subtitle'
                            ELSE 'Video' END,
                       NULLIF("VideoUrl", ''),
                       CASE WHEN "VideoUrl" <> '' THEN "VideoUrlHash" END,
                       "Time"
                FROM (
                    SELECT *,
                           ROW_NUMBER() OVER (
                               PARTITION BY "VersionId", "DownloadPath", CASE WHEN "DownloadPath" = '' THEN "VideoUrlHash" END
                               ORDER BY CASE WHEN "VideoUrl" = '' THEN "Id" ELSE -"Id" END) AS "Rank"
                    FROM "OldHistory"
                    WHERE "DownloadPath" <> '' OR "VideoUrl" <> '')
                WHERE "Rank" = 1;
                """);

            // The other addresses of such a file still tell that the entry is known, if it gets another ID.
            migrationBuilder.Sql("""
                INSERT INTO "Files" ("Id", "VersionId", "Origin", "Url", "UrlHash", "CreatedAt")
                SELECT MIN("Id"), "VersionId", 'Replaced', MIN("VideoUrl"), "VideoUrlHash", MIN("Time")
                FROM "OldHistory" AS "Old"
                WHERE "VideoUrl" <> ''
                  AND NOT EXISTS (SELECT 1 FROM "Files" WHERE "Files"."VersionId" = "Old"."VersionId" AND "Files"."UrlHash" = "Old"."VideoUrlHash")
                GROUP BY "VersionId", "VideoUrlHash";
                """);

            migrationBuilder.Sql("""DROP TABLE "OldHistory"; DROP TABLE "OldEntries";""");
        }
    }
}
