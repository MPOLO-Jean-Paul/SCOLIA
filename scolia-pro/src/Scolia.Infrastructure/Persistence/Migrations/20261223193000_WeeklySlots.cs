using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Scolia.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ScoliaDbContext))]
[Migration("20261223193000_WeeklySlots")]
public sealed class WeeklySlots : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("CreneauxHebdomadaires", table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            AssignmentId = table.Column<Guid>(type: "TEXT", nullable: false),
            Day = table.Column<int>(type: "INTEGER", nullable: false),
            StartMinute = table.Column<int>(type: "INTEGER", nullable: false),
            EndMinute = table.Column<int>(type: "INTEGER", nullable: false),
            CancelReason = table.Column<string>(type: "TEXT", nullable: true),
            CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
            CreatedBy = table.Column<string>(type: "TEXT", nullable: true),
            UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
            UpdatedBy = table.Column<string>(type: "TEXT", nullable: true),
            Version = table.Column<long>(type: "INTEGER", nullable: false),
        }, constraints: table => table.PrimaryKey("PK_CreneauxHebdomadaires", x => x.Id));
        migrationBuilder.CreateIndex("IX_CreneauxHebdomadaires_AssignmentId", "CreneauxHebdomadaires", "AssignmentId");
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("CreneauxHebdomadaires");
}
