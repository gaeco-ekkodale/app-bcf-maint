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
    public partial class GraphProjectionNetRebuild : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "graph_node_rebuild");

            migrationBuilder.DropTable(
                name: "graph_relation_rebuild");

            migrationBuilder.DropColumn(
                name: "rebuild_started_at",
                table: "graph_checkpoint");

            migrationBuilder.DropColumn(
                name: "topic_id",
                table: "graph_checkpoint");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "rebuild_started_at",
                table: "graph_checkpoint",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "topic_id",
                table: "graph_checkpoint",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "graph_node_rebuild",
                columns: table => new
                {
                    use_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    node_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    content_hash = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_graph_node_rebuild", x => new { x.use_case_id, x.node_id });
                });

            migrationBuilder.CreateTable(
                name: "graph_relation_rebuild",
                columns: table => new
                {
                    use_case_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    predicate = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    @object = table.Column<string>(name: "object", type: "text", nullable: false, collation: "C"),
                    content_hash = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_graph_relation_rebuild", x => new { x.use_case_id, x.subject, x.predicate, x.@object });
                });
        }
    }
}
