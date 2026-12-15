// Copyright (c) 2026 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Gaeco.BcfMaint.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AssignedUseCases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ifc_file_building_node_id",
                table: "ifc_file");

            migrationBuilder.DropIndex(
                name: "IX_bcf_project_building_node_id",
                table: "bcf_project");

            migrationBuilder.AddColumn<Guid>(
                name: "use_case_id",
                table: "bcf_project",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateTable(
                name: "usecase_checkpoint",
                columns: table => new
                {
                    topic = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    partition = table.Column<int>(type: "integer", nullable: false),
                    next_offset = table.Column<long>(type: "bigint", nullable: false),
                    topic_id = table.Column<string>(type: "text", nullable: true),
                    generation = table.Column<long>(type: "bigint", nullable: false),
                    rebuilding = table.Column<bool>(type: "boolean", nullable: false),
                    consumer_group = table.Column<string>(type: "text", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_usecase_checkpoint", x => new { x.topic, x.partition });
                });

            migrationBuilder.CreateTable(
                name: "usecase_use_case",
                columns: table => new
                {
                    use_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    description = table.Column<string>(type: "text", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    content_hash = table.Column<string>(type: "text", nullable: false),
                    generation = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_usecase_use_case", x => x.use_case_id);
                });

            migrationBuilder.CreateTable(
                name: "usecase_use_case_rebuild",
                columns: table => new
                {
                    use_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content_hash = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_usecase_use_case_rebuild", x => x.use_case_id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ifc_file_use_case_id_building_node_id",
                table: "ifc_file",
                columns: new[] { "use_case_id", "building_node_id" });

            migrationBuilder.CreateIndex(
                name: "IX_bcf_project_use_case_id_building_node_id",
                table: "bcf_project",
                columns: new[] { "use_case_id", "building_node_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "usecase_checkpoint");

            migrationBuilder.DropTable(
                name: "usecase_use_case");

            migrationBuilder.DropTable(
                name: "usecase_use_case_rebuild");

            migrationBuilder.DropIndex(
                name: "IX_ifc_file_use_case_id_building_node_id",
                table: "ifc_file");

            migrationBuilder.DropIndex(
                name: "IX_bcf_project_use_case_id_building_node_id",
                table: "bcf_project");

            migrationBuilder.DropColumn(
                name: "use_case_id",
                table: "bcf_project");

            migrationBuilder.CreateIndex(
                name: "IX_ifc_file_building_node_id",
                table: "ifc_file",
                column: "building_node_id");

            migrationBuilder.CreateIndex(
                name: "IX_bcf_project_building_node_id",
                table: "bcf_project",
                column: "building_node_id",
                unique: true);
        }
    }
}
