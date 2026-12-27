using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Scolia.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ScoliaDbContext))]
[Migration("20261227111500_WeeklyLeadershipTimetable")]
public sealed class WeeklyLeadershipTimetable : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        // Les lignes historiques restent récurrentes (NULL) : aucune conversion, aucun effacement.
        m.AddColumn<DateOnly>("WeekStart", "CreneauxHebdomadaires", nullable: true);
        m.AddColumn<string>("Room", "CreneauxHebdomadaires", maxLength: 80, nullable: true);
        m.AddColumn<Guid>("JointSessionId", "CreneauxHebdomadaires", nullable: true);
        m.AddColumn<int>("PlanningSemester", "CreneauxHebdomadaires", nullable: true);
        m.CreateIndex("IX_CreneauxHebdomadaires_WeekStart_Day", "CreneauxHebdomadaires", new[] { "WeekStart", "Day" });
        m.CreateIndex("IX_CreneauxHebdomadaires_JointSessionId", "CreneauxHebdomadaires", "JointSessionId");
        m.CreateTable("GrillesHoraires", table => new
        {
            Id = table.Column<Guid>(nullable: false),
            SchoolId = table.Column<Guid>(nullable: false),
            Day = table.Column<int>(nullable: false),
            StartMinute = table.Column<int>(nullable: false),
            EndMinute = table.Column<int>(nullable: false),
            Kind = table.Column<int>(nullable: false),
            CreatedAtUtc = table.Column<DateTime>(nullable: false),
            CreatedBy = table.Column<string>(nullable: true),
            UpdatedAtUtc = table.Column<DateTime>(nullable: true),
            UpdatedBy = table.Column<string>(nullable: true),
            Version = table.Column<long>(nullable: false),
        }, constraints: table =>
        {
            table.PrimaryKey("PK_GrillesHoraires", x => x.Id);
            table.ForeignKey("FK_GrillesHoraires_Etablissement_SchoolId", x => x.SchoolId, "Etablissement", "Id",
                onDelete: ReferentialAction.Restrict);
        });
        m.CreateIndex("IX_GrillesHoraires_SchoolId_Day_StartMinute", "GrillesHoraires", new[] { "SchoolId", "Day", "StartMinute" }, unique: true);
    }

    protected override void Down(MigrationBuilder m)
    {
        m.DropTable("GrillesHoraires");
        m.DropIndex("IX_CreneauxHebdomadaires_JointSessionId", "CreneauxHebdomadaires");
        m.DropIndex("IX_CreneauxHebdomadaires_WeekStart_Day", "CreneauxHebdomadaires");
        m.DropColumn("PlanningSemester", "CreneauxHebdomadaires");
        m.DropColumn("JointSessionId", "CreneauxHebdomadaires");
        m.DropColumn("Room", "CreneauxHebdomadaires");
        m.DropColumn("WeekStart", "CreneauxHebdomadaires");
    }
}
