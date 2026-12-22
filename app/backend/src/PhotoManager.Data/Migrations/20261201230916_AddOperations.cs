using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PhotoManager.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ops_fault_drills",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    scenario = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    started_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    stopped_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    stopped_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ops_fault_drills", x => x.id);
                    table.CheckConstraint("ck_ops_fault_drills_duration", "ends_at > started_at AND ends_at <= started_at + interval '60 minutes'");
                });

            migrationBuilder.CreateTable(
                name: "ops_reviews",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workflow_run_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    requested_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    stage = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    verdict = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    summary = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    tool_rounds = table.Column<int>(type: "integer", nullable: false),
                    input_tokens = table.Column<long>(type: "bigint", nullable: false),
                    output_tokens = table.Column<long>(type: "bigint", nullable: false),
                    cost_usd = table.Column<decimal>(type: "numeric(10,4)", precision: 10, scale: 4, nullable: false),
                    dropped_findings = table.Column<int>(type: "integer", nullable: false),
                    signals = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    fault_drill_id = table.Column<Guid>(type: "uuid", nullable: true),
                    fault_scenario = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    fault_detected = table.Column<bool>(type: "boolean", nullable: true),
                    second_opinion_state = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    second_opinion_run_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    second_opinion_requested_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    second_opinion_model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    second_opinion_verdict = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    second_opinion_summary = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    second_opinion_input_tokens = table.Column<long>(type: "bigint", nullable: false),
                    second_opinion_output_tokens = table.Column<long>(type: "bigint", nullable: false),
                    second_opinion_cost_usd = table.Column<decimal>(type: "numeric(10,4)", precision: 10, scale: 4, nullable: false),
                    second_opinion_fault_detected = table.Column<bool>(type: "boolean", nullable: true),
                    second_opinion_completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ops_reviews", x => x.id);
                    table.ForeignKey(
                        name: "fk_ops_reviews_ops_fault_drills_fault_drill_id",
                        column: x => x.fault_drill_id,
                        principalTable: "ops_fault_drills",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ops_evidence",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    review_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    source = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    detail = table.Column<string>(type: "text", nullable: false),
                    link = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ops_evidence", x => x.id);
                    table.CheckConstraint("ck_ops_evidence_ordinal", "ordinal > 0");
                    table.ForeignKey(
                        name: "fk_ops_evidence_ops_reviews_review_id",
                        column: x => x.review_id,
                        principalTable: "ops_reviews",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ops_findings",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    review_id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    severity = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    title = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    component = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    hypothesis = table.Column<string>(type: "character varying(1200)", maxLength: 1200, nullable: false),
                    evidence = table.Column<List<int>>(type: "integer[]", nullable: false),
                    next_actions = table.Column<List<string>>(type: "text[]", nullable: false),
                    agreement = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    agreement_comment = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ops_findings", x => x.id);
                    table.CheckConstraint("ck_ops_findings_ordinal", "ordinal > 0");
                    table.ForeignKey(
                        name: "fk_ops_findings_ops_reviews_review_id",
                        column: x => x.review_id,
                        principalTable: "ops_reviews",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ops_review_events",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    review_id = table.Column<Guid>(type: "uuid", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    message = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ops_review_events", x => x.id);
                    table.ForeignKey(
                        name: "fk_ops_review_events_ops_reviews_review_id",
                        column: x => x.review_id,
                        principalTable: "ops_reviews",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ops_review_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    review_id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ops_review_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_ops_review_runs_ops_reviews_review_id",
                        column: x => x.review_id,
                        principalTable: "ops_reviews",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ops_tool_calls",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    review_id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    generation = table.Column<int>(type: "integer", nullable: false),
                    round = table.Column<int>(type: "integer", nullable: false),
                    ordinal = table.Column<int>(type: "integer", nullable: false),
                    call_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    arguments = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    evidence_ordinal = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ops_tool_calls", x => x.id);
                    table.CheckConstraint("ck_ops_tool_calls_ordinal", "ordinal > 0");
                    table.ForeignKey(
                        name: "fk_ops_tool_calls_ops_reviews_review_id",
                        column: x => x.review_id,
                        principalTable: "ops_reviews",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ops_transcripts",
                columns: table => new
                {
                    review_id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    generation = table.Column<int>(type: "integer", nullable: false),
                    messages = table.Column<string>(type: "jsonb", nullable: false),
                    calls = table.Column<int>(type: "integer", nullable: false),
                    done = table.Column<bool>(type: "boolean", nullable: false),
                    input_tokens = table.Column<long>(type: "bigint", nullable: false),
                    output_tokens = table.Column<long>(type: "bigint", nullable: false),
                    last_input_tokens = table.Column<long>(type: "bigint", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ops_transcripts", x => new { x.review_id, x.agent });
                    table.ForeignKey(
                        name: "fk_ops_transcripts_ops_reviews_review_id",
                        column: x => x.review_id,
                        principalTable: "ops_reviews",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ops_evidence_review_id_ordinal",
                table: "ops_evidence",
                columns: new[] { "review_id", "ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_ops_fault_drills_ends_at",
                table: "ops_fault_drills",
                column: "ends_at");

            migrationBuilder.CreateIndex(
                name: "ix_ops_findings_review_id_agent_ordinal",
                table: "ops_findings",
                columns: new[] { "review_id", "agent", "ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_ops_review_events_review_id_id",
                table: "ops_review_events",
                columns: new[] { "review_id", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_ops_review_runs_agent_started_at",
                table: "ops_review_runs",
                columns: new[] { "agent", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_ops_review_runs_review_id",
                table: "ops_review_runs",
                column: "review_id");

            migrationBuilder.CreateIndex(
                name: "ix_ops_reviews_fault_drill_id",
                table: "ops_reviews",
                column: "fault_drill_id");

            migrationBuilder.CreateIndex(
                name: "ix_ops_reviews_started_at",
                table: "ops_reviews",
                column: "started_at",
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "ix_ops_tool_calls_review_id_agent_generation_round",
                table: "ops_tool_calls",
                columns: new[] { "review_id", "agent", "generation", "round" });

            migrationBuilder.CreateIndex(
                name: "ix_ops_tool_calls_review_id_ordinal",
                table: "ops_tool_calls",
                columns: new[] { "review_id", "ordinal" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ops_evidence");

            migrationBuilder.DropTable(
                name: "ops_findings");

            migrationBuilder.DropTable(
                name: "ops_review_events");

            migrationBuilder.DropTable(
                name: "ops_review_runs");

            migrationBuilder.DropTable(
                name: "ops_tool_calls");

            migrationBuilder.DropTable(
                name: "ops_transcripts");

            migrationBuilder.DropTable(
                name: "ops_reviews");

            migrationBuilder.DropTable(
                name: "ops_fault_drills");
        }
    }
}
