using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Scolia.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ScoliaDbContext))]
[Migration("20261227140000_DailyStudentAttendance")]
public sealed class DailyStudentAttendance : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>("AttendanceRosterKey", "Inscriptions", type:"TEXT", nullable:false, defaultValue:Guid.Empty);
        // Un jeton aléatoire par ancienne inscription, et jamais son identifiant réel.
        migrationBuilder.Sql("UPDATE Inscriptions SET AttendanceRosterKey=upper(hex(randomblob(4))||'-'||hex(randomblob(2))||'-'||hex(randomblob(2))||'-'||hex(randomblob(2))||'-'||hex(randomblob(6)))");
        migrationBuilder.CreateIndex("IX_Inscriptions_AttendanceRosterKey", "Inscriptions", "AttendanceRosterKey", unique:true);
        migrationBuilder.AddColumn<bool>("TeacherRegister", "JoursDeCours", type:"INTEGER", nullable:false, defaultValue:false);
        migrationBuilder.AddColumn<long>("AttendanceRevision", "JoursDeCours", type:"INTEGER", nullable:false, defaultValue:0L);
        migrationBuilder.AddColumn<DateTime>("FinalizedAtUtc", "JoursDeCours", type:"TEXT", nullable:true);
        migrationBuilder.AddColumn<Guid>("FinalizedByUserId", "JoursDeCours", type:"TEXT", nullable:true);
        migrationBuilder.CreateTable("OperationsPresenceApprenants", table => new
        {
            Id = table.Column<Guid>(type:"TEXT", nullable:false),
            DayId = table.Column<Guid>(type:"TEXT", nullable:false),
            SchoolId = table.Column<Guid>(type:"TEXT", nullable:false),
            AcademicYearId = table.Column<Guid>(type:"TEXT", nullable:false),
            PromotionId = table.Column<Guid>(type:"TEXT", nullable:false),
            Date = table.Column<DateOnly>(type:"TEXT", nullable:false),
            ActorId = table.Column<Guid>(type:"TEXT", nullable:false),
            Digest = table.Column<string>(type:"TEXT", maxLength:64, nullable:false),
            Revision = table.Column<long>(type:"INTEGER", nullable:false),
            Finalized = table.Column<bool>(type:"INTEGER", nullable:false),
            CreatedAtUtc = table.Column<DateTime>(type:"TEXT", nullable:false),
            CreatedBy = table.Column<string>(type:"TEXT", nullable:true),
            UpdatedAtUtc = table.Column<DateTime>(type:"TEXT", nullable:true),
            UpdatedBy = table.Column<string>(type:"TEXT", nullable:true),
            Version = table.Column<long>(type:"INTEGER", nullable:false)
        }, constraints:table=>table.PrimaryKey("PK_OperationsPresenceApprenants", x=>x.Id));
        migrationBuilder.CreateIndex("IX_OperationsPresenceApprenants_PromotionId_Date", "OperationsPresenceApprenants", new[]{"PromotionId","Date"});
    }
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Retour destructif refusé : restaurer une sauvegarde vérifiée.");
}
