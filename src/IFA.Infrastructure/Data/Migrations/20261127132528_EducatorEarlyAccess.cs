using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IFA.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class EducatorEarlyAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "EarlyAccessWorkspaceId",
                table: "Learners",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "EducatorOnboardingPending",
                table: "Learners",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "GoogleSubject",
                table: "Learners",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ContentProtectionEnabled",
                table: "Courses",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_Learners_EarlyAccessWorkspaceId",
                table: "Learners",
                column: "EarlyAccessWorkspaceId");

            migrationBuilder.CreateIndex(
                name: "IX_Learners_GoogleSubject",
                table: "Learners",
                column: "GoogleSubject",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Learners_EducatorWorkspaces_EarlyAccessWorkspaceId",
                table: "Learners",
                column: "EarlyAccessWorkspaceId",
                principalTable: "EducatorWorkspaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Learners_EducatorWorkspaces_EarlyAccessWorkspaceId",
                table: "Learners");

            migrationBuilder.DropIndex(
                name: "IX_Learners_EarlyAccessWorkspaceId",
                table: "Learners");

            migrationBuilder.DropIndex(
                name: "IX_Learners_GoogleSubject",
                table: "Learners");

            migrationBuilder.DropColumn(
                name: "EarlyAccessWorkspaceId",
                table: "Learners");

            migrationBuilder.DropColumn(
                name: "EducatorOnboardingPending",
                table: "Learners");

            migrationBuilder.DropColumn(
                name: "GoogleSubject",
                table: "Learners");

            migrationBuilder.DropColumn(
                name: "ContentProtectionEnabled",
                table: "Courses");
        }
    }
}
