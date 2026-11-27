using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IFA.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddLmsHardeningInvitationsAndAccessibleMedia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CourseIdsJson",
                table: "WorkspaceInvitations",
                type: "jsonb",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "CustomMessage",
                table: "WorkspaceInvitations",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CaptionUrl",
                table: "ReleaseLessons",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TranscriptLanguage",
                table: "ReleaseLessons",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "en");

            migrationBuilder.AddColumn<string>(
                name: "TranscriptText",
                table: "ReleaseLessons",
                type: "character varying(100000)",
                maxLength: 100000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "VideoUrl",
                table: "ReleaseLessons",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CaptionUrl",
                table: "Lessons",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TranscriptLanguage",
                table: "Lessons",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "en");

            migrationBuilder.AddColumn<string>(
                name: "TranscriptText",
                table: "Lessons",
                type: "character varying(100000)",
                maxLength: 100000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "VideoUrl",
                table: "Lessons",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ArchivedAt",
                table: "Courses",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsArchived",
                table: "Courses",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CourseIdsJson",
                table: "WorkspaceInvitations");

            migrationBuilder.DropColumn(
                name: "CustomMessage",
                table: "WorkspaceInvitations");

            migrationBuilder.DropColumn(
                name: "CaptionUrl",
                table: "ReleaseLessons");

            migrationBuilder.DropColumn(
                name: "TranscriptLanguage",
                table: "ReleaseLessons");

            migrationBuilder.DropColumn(
                name: "TranscriptText",
                table: "ReleaseLessons");

            migrationBuilder.DropColumn(
                name: "VideoUrl",
                table: "ReleaseLessons");

            migrationBuilder.DropColumn(
                name: "CaptionUrl",
                table: "Lessons");

            migrationBuilder.DropColumn(
                name: "TranscriptLanguage",
                table: "Lessons");

            migrationBuilder.DropColumn(
                name: "TranscriptText",
                table: "Lessons");

            migrationBuilder.DropColumn(
                name: "VideoUrl",
                table: "Lessons");

            migrationBuilder.DropColumn(
                name: "ArchivedAt",
                table: "Courses");

            migrationBuilder.DropColumn(
                name: "IsArchived",
                table: "Courses");
        }
    }
}
