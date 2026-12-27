using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Scolia.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ScoliaDbContext))]
[Migration("20261223192000_LessonLogs")]
public sealed class LessonLogs : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("CahierMatieres", table => new
        {
            Id = table.Column<Guid>(type: "TEXT", nullable: false),
            CourseId = table.Column<Guid>(type: "TEXT", nullable: false),
            TeacherId = table.Column<Guid>(type: "TEXT", nullable: false),
            Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
            Minutes = table.Column<int>(type: "INTEGER", nullable: false),
            Topic = table.Column<string>(type: "TEXT", nullable: false),
            CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
            CreatedBy = table.Column<string>(type: "TEXT", nullable: true),
            UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
            UpdatedBy = table.Column<string>(type: "TEXT", nullable: true),
            Version = table.Column<long>(type: "INTEGER", nullable: false),
        }, constraints: table => table.PrimaryKey("PK_CahierMatieres", x => x.Id));
        migrationBuilder.CreateIndex("IX_CahierMatieres_CourseId_Date", "CahierMatieres", new[] { "CourseId", "Date" });
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("CahierMatieres");
}
