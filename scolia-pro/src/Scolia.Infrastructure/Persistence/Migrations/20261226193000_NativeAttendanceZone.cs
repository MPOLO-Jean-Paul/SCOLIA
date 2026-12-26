using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Scolia.Infrastructure.Persistence.Migrations;

[DbContext(typeof(ScoliaDbContext))]
[Migration("20261226193000_NativeAttendanceZone")]
public sealed class NativeAttendanceZone : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(name: "LocationMeasuredAt", table: "PointageEnseignants", type: "INTEGER", nullable: true);
        migrationBuilder.AddColumn<Guid>(name: "StaffAttendanceZoneVersion", table: "Etablissement", type: "TEXT", nullable: true);
        migrationBuilder.AddColumn<double>(name: "StaffAttendanceLatitude", table: "Etablissement", type: "REAL", nullable: true);
        migrationBuilder.AddColumn<double>(name: "StaffAttendanceLongitude", table: "Etablissement", type: "REAL", nullable: true);
        migrationBuilder.AddColumn<int>(name: "StaffAttendanceRadiusMeters", table: "Etablissement", type: "INTEGER", nullable: true);
        migrationBuilder.AddColumn<double>(name: "StaffAttendanceAccuracyMeters", table: "Etablissement", type: "REAL", nullable: true);
        migrationBuilder.AddColumn<DateTime>(name: "StaffAttendanceUpdatedUtc", table: "Etablissement", type: "TEXT", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Retour destructif refusé : restaurer une sauvegarde vérifiée.");
}
