using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Toolshed.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "clock_state",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false),
                    offset_milliseconds = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_clock_state", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "idempotency_records",
                columns: table => new
                {
                    member_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    key = table.Column<string>(type: "text", nullable: false),
                    fingerprint = table.Column<string>(type: "text", nullable: false),
                    completed = table.Column<bool>(type: "boolean", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: true),
                    content_type = table.Column<string>(type: "text", nullable: true),
                    body = table.Column<byte[]>(type: "bytea", nullable: true),
                    location = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_idempotency_records", x => new { x.member_id, x.key });
                });

            migrationBuilder.CreateTable(
                name: "members",
                columns: table => new
                {
                    id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    email = table.Column<string>(type: "text", nullable: false),
                    email_lower = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    display_name = table.Column<string>(type: "text", nullable: false),
                    display_name_lower = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    role = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    is_built_in = table.Column<bool>(type: "boolean", nullable: false),
                    api_key_hash = table.Column<string>(type: "text", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_members", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "tools",
                columns: table => new
                {
                    id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    asset_tag = table.Column<string>(type: "text", nullable: false),
                    name = table.Column<string>(type: "text", nullable: false),
                    name_lower = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    description = table.Column<string>(type: "text", nullable: true),
                    description_lower = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    category = table.Column<string>(type: "text", nullable: false),
                    tags = table.Column<string[]>(type: "text[]", nullable: false),
                    condition = table.Column<string>(type: "text", nullable: false),
                    daily_fee_cents = table.Column<long>(type: "bigint", nullable: false),
                    deposit_cents = table.Column<long>(type: "bigint", nullable: false),
                    retired = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tools", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "reservations",
                columns: table => new
                {
                    id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    tool_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    member_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    start_date = table.Column<DateOnly>(type: "date", nullable: false),
                    end_date = table.Column<DateOnly>(type: "date", nullable: false),
                    daily_fee_cents = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    loan_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reservations", x => x.id);
                    table.ForeignKey(
                        name: "fk_reservations_member_id",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_reservations_tool_id",
                        column: x => x.tool_id,
                        principalTable: "tools",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "loans",
                columns: table => new
                {
                    id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    tool_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    member_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    reservation_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    checkout_date = table.Column<DateOnly>(type: "date", nullable: false),
                    due_date = table.Column<DateOnly>(type: "date", nullable: false),
                    returned_date = table.Column<DateOnly>(type: "date", nullable: true),
                    return_condition = table.Column<string>(type: "text", nullable: true),
                    daily_fee_cents = table.Column<long>(type: "bigint", nullable: false),
                    deposit_cents = table.Column<long>(type: "bigint", nullable: false),
                    deposit_status = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_loans", x => x.id);
                    table.ForeignKey(
                        name: "fk_loans_member_id",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_loans_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_loans_tool_id",
                        column: x => x.tool_id,
                        principalTable: "tools",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ledger_entries",
                columns: table => new
                {
                    id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    member_id = table.Column<string>(type: "text", nullable: false, collation: "C"),
                    type = table.Column<string>(type: "text", nullable: false),
                    amount_cents = table.Column<long>(type: "bigint", nullable: false),
                    posted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    loan_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    reservation_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    waives_entry_id = table.Column<string>(type: "text", nullable: true, collation: "C"),
                    tool_id = table.Column<string>(type: "text", nullable: true, collation: "C")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ledger_entries", x => x.id);
                    table.ForeignKey(
                        name: "fk_ledger_entries_loan_id",
                        column: x => x.loan_id,
                        principalTable: "loans",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_ledger_entries_member_id",
                        column: x => x.member_id,
                        principalTable: "members",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_ledger_entries_reservation_id",
                        column: x => x.reservation_id,
                        principalTable: "reservations",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_ledger_entries_tool_id",
                        column: x => x.tool_id,
                        principalTable: "tools",
                        principalColumn: "id");
                    table.ForeignKey(
                        name: "fk_ledger_entries_waives_entry_id",
                        column: x => x.waives_entry_id,
                        principalTable: "ledger_entries",
                        principalColumn: "id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_ledger_entries_loan_id",
                table: "ledger_entries",
                column: "loan_id");

            migrationBuilder.CreateIndex(
                name: "IX_ledger_entries_member_id_posted_at",
                table: "ledger_entries",
                columns: new[] { "member_id", "posted_at" });

            migrationBuilder.CreateIndex(
                name: "IX_ledger_entries_reservation_id",
                table: "ledger_entries",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "IX_ledger_entries_tool_id",
                table: "ledger_entries",
                column: "tool_id");

            migrationBuilder.CreateIndex(
                name: "ux_ledger_entries_waives_entry_id",
                table: "ledger_entries",
                column: "waives_entry_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_loans_member_id_status",
                table: "loans",
                columns: new[] { "member_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_loans_reservation_id",
                table: "loans",
                column: "reservation_id");

            migrationBuilder.CreateIndex(
                name: "IX_loans_tool_id_status",
                table: "loans",
                columns: new[] { "tool_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_members_api_key_hash",
                table: "members",
                column: "api_key_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_members_created_at_id",
                table: "members",
                columns: new[] { "created_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_members_email_lower",
                table: "members",
                column: "email_lower",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_reservations_member_id_status",
                table: "reservations",
                columns: new[] { "member_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_reservations_reserved_start",
                table: "reservations",
                column: "start_date",
                filter: "status = 'reserved'");

            migrationBuilder.CreateIndex(
                name: "IX_reservations_tool_id_status",
                table: "reservations",
                columns: new[] { "tool_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_tools_name_lower_id",
                table: "tools",
                columns: new[] { "name_lower", "id" });

            migrationBuilder.CreateIndex(
                name: "ux_tools_asset_tag_active",
                table: "tools",
                column: "asset_tag",
                unique: true,
                filter: "NOT retired");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "clock_state");

            migrationBuilder.DropTable(
                name: "idempotency_records");

            migrationBuilder.DropTable(
                name: "ledger_entries");

            migrationBuilder.DropTable(
                name: "loans");

            migrationBuilder.DropTable(
                name: "reservations");

            migrationBuilder.DropTable(
                name: "members");

            migrationBuilder.DropTable(
                name: "tools");
        }
    }
}
