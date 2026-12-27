using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Scolia.Domain.Academics;
using Scolia.Domain.Deliberation;
using Scolia.Domain.Finance;
using Scolia.Domain.School;
using Scolia.Domain.Security;
using Scolia.Domain.Staff;
using Scolia.Domain.Students;
using Scolia.Infrastructure.Persistence;

namespace Scolia.Tests;

/// <summary>Vraie migration d'un schéma antérieur du natif, avec lignes anciennes synthétiques.
/// Le modèle EF courant est contrôlé par le migrateur : aucune désactivation des vérifications.</summary>
public sealed class IntegratedLeadershipMigrationTests
{
    [Fact]
    public async Task Upgrade_old_synthetic_school_preserves_receipt_marks_staff_payroll_and_legacy_attendance()
    {
        await using var connection=new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options=new DbContextOptionsBuilder<ScoliaDbContext>().UseSqlite(connection).Options;
        var now=new DateTime(2026,12,1,12,0,0,DateTimeKind.Utc);
        var date=new DateOnly(2026,12,1);
        var school=new SchoolProfile{Name="Ecole de recette ancienne",ShortName="RECETTE"};
        var year=new AcademicYear{Label="2026-2027",StartDate=new(2026,9,1),EndDate=new(2027,6,30),IsCurrent=true};
        var promotion=new Promotion{AcademicYearId=year.Id,Code="REC1",Name="Promotion de recette",Level=1};
        var students=new[]{
            new Student{Matricule="REC001",LastName="ALPHA",MiddleName="FICTIF",FirstName="RECETTE",Gender=Gender.F},
            new Student{Matricule="REC002",LastName="BETA",MiddleName="FICTIF",FirstName="RECETTE",Gender=Gender.M}
        };
        foreach(var student in students)student.RefreshKeys();
        var staff=new StaffMember{Number="ENS001",LastName="ENSEIGNANT",FirstName="RECETTE",Function="Enseignant",HireDate=date.AddMonths(-1),BaseSalary=10000m};
        var teacher=new AppUser{UserName="recette",NormalizedUserName="RECETTE",DisplayName="Enseignant recette",Role=Role.Enseignant,StaffMemberId=staff.Id,PasswordHash="synthetique-inutilise"};
        var course=new Course{AcademicYearId=year.Id,PromotionId=promotion.Id,Number=1,Name="Anatomie recette",Hours=30m,MaxScore=20m};
        var assignment=new CourseAssignment{CourseId=course.Id,TeacherId=staff.Id,StartedOn=date,AssignedByName="Recette"};
        var enrollmentIds=new[]{Guid.NewGuid(),Guid.NewGuid()};
        var oldDay=Guid.NewGuid();var oldSlot=Guid.NewGuid();var oldPayroll=Guid.NewGuid();
        var receipt=new Receipt{Number="RC-2026-000001",VerificationCode="SYNTHETIQUE",Date=date,StudentId=students[0].Id,
            EnrollmentId=enrollmentIds[0],AcademicYearId=year.Id,Amount=25000m,Method=PaymentMethod.Especes,CashierName="Recette"};
        var mark=new CourseMark{EnrollmentId=enrollmentIds[0],CourseId=course.Id,Kind=(MarkKind)0,Value=14m,EnteredAnonymously=true};
        var attendance=new AttendanceRecord{EnrollmentId=enrollmentIds[0],Date=date,Status=AttendanceStatus.Present};
        await using(var legacy=new ScoliaDbContext(options))
        {
            await legacy.Database.GetService<IMigrator>().MigrateAsync("20261226193000_NativeAttendanceZone");
            Assert.DoesNotContain("20261227140000_DailyStudentAttendance",await legacy.Database.GetAppliedMigrationsAsync());
            // Seules les tables inchangées sont initialisées par le modèle courant.
            legacy.Schools.Add(school);legacy.AcademicYears.Add(year);legacy.Staff.Add(staff);legacy.Students.AddRange(students);
            legacy.Promotions.Add(promotion);legacy.Courses.Add(course);legacy.CourseAssignments.Add(assignment);legacy.Users.Add(teacher);
            await legacy.SaveChangesAsync();
            // Les quatre tables modifiées par les nouvelles migrations reçoivent précisément
            // les anciennes colonnes (pas les nouvelles), comme un vrai fichier 1.3.50.
            for(int i=0;i<students.Length;i++)
                await legacy.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO Inscriptions(Id,AcademicYearId,CreatedAtUtc,EnrolledOn,IsReEnrollment,PromotionId,Status,StudentId,Version)
                    VALUES ({enrollmentIds[i]},{year.Id},{now},{date},0,{promotion.Id},0,{students[i].Id},3)
                    """);
            await legacy.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO JoursDeCours(Id,AcademicYearId,CreatedAtUtc,Date,PromotionId,Version)
                VALUES ({oldDay},{year.Id},{now},{date},{promotion.Id},2)
                """);
            await legacy.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO CreneauxHebdomadaires(Id,AssignmentId,Day,StartMinute,EndMinute,CreatedAtUtc,Version)
                VALUES ({oldSlot},{assignment.Id},1,450,500,{now},2)
                """);
            // Les sommes anciennes sont stockées en centimes.
            await legacy.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO Paie(Id,StaffMemberId,Period,BaseSalary,Allowances,Deductions,Advances,Net,Status,PaidOn,CreatedAtUtc,Version)
                VALUES ({oldPayroll},{staff.Id},{"2026-11"},1000000,0,0,0,1000000,2,{date},{now},4)
                """);
            legacy.Receipts.Add(receipt);legacy.CourseMarks.Add(mark);legacy.Attendance.Add(attendance);
            await legacy.SaveChangesAsync();
        }
        await using var upgraded=new ScoliaDbContext(options);
        await upgraded.Database.MigrateAsync();
        Assert.True(await upgraded.Database.CanConnectAsync());
        var migrations=(await upgraded.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.Contains("20261227111500_WeeklyLeadershipTimetable",migrations);
        Assert.Contains("20261227113000_LeadershipTeachingRecords",migrations);
        Assert.Contains("20261227140000_DailyStudentAttendance",migrations);
        Assert.Equal(2,await upgraded.Students.CountAsync());
        var rows=await upgraded.Enrollments.OrderBy(x=>x.Id).ToListAsync();
        Assert.Equal(2,rows.Count);Assert.Equal(2,rows.Select(x=>x.AttendanceRosterKey).Distinct().Count());
        Assert.All(rows,row=>{Assert.NotEqual(Guid.Empty,row.AttendanceRosterKey);Assert.NotEqual(row.Id,row.AttendanceRosterKey);Assert.Equal(3,row.Version);});
        var savedDay=await upgraded.CourseDays.SingleAsync();
        Assert.Equal(oldDay,savedDay.Id);Assert.False(savedDay.TeacherRegister);Assert.Equal(0,savedDay.AttendanceRevision);Assert.Null(savedDay.FinalizedAtUtc);
        var savedSlot=await upgraded.WeeklySlots.SingleAsync();
        Assert.Equal(oldSlot,savedSlot.Id);Assert.Equal(450,savedSlot.StartMinute);Assert.Equal(500,savedSlot.EndMinute);Assert.Null(savedSlot.WeekStart);Assert.Null(savedSlot.JointSessionId);
        var paid=await upgraded.Payroll.SingleAsync();
        Assert.Equal(oldPayroll,paid.Id);Assert.Equal(PayrollStatus.Paye,paid.Status);Assert.Equal(10000m,paid.Net);Assert.Null(paid.TeachingDraftId);
        Assert.Equal(25000m,(await upgraded.Receipts.SingleAsync()).Amount);
        Assert.Equal(14m,(await upgraded.CourseMarks.SingleAsync()).Value);
        Assert.Equal(AttendanceStatus.Present,(await upgraded.Attendance.SingleAsync()).Status);
        Assert.Equal(Role.Enseignant,(await upgraded.Users.SingleAsync()).Role);
        Assert.Empty(await upgraded.TeacherPayrollDrafts.ToListAsync());
        Assert.Empty(await upgraded.StudentAttendanceOperations.ToListAsync());
        Assert.Empty(await upgraded.TimetableGridPeriods.ToListAsync());
        await using var foreignKeys=connection.CreateCommand();foreignKeys.CommandText="PRAGMA foreign_key_check";
        await using var violations=await foreignKeys.ExecuteReaderAsync();Assert.False(await violations.ReadAsync());
    }
}
