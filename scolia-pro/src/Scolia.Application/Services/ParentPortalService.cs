using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Domain.Common;
using Scolia.Domain.Security;
using Scolia.Domain.Students;
using Scolia.Domain.Deliberation;
using Scolia.Domain.School;

namespace Scolia.Application.Services;

public sealed record ParentAuthorizationInput(string GuardianName, bool AuthorityVerified, string VerificationReason);
public sealed record ParentAccessDto(Guid UserId, string GuardianName, string UserName, bool Active);
public sealed record ParentCredentialsDto(Guid UserId, string UserName, string ProvisionalCode);
public sealed record ParentRevocationInput(string Reason);
public sealed record ParentAttendanceDto(DateOnly Date, string Status);
public sealed record ParentResultDto(string Period, decimal Percent, string Decision, string Mention);
public sealed record ParentSummaryDto(string FullName, string Year, string Promotion, string Currency, decimal TotalNet, decimal Paid, decimal Balance,
    IReadOnlyList<ParentAttendanceDto> Attendance, IReadOnlyList<ParentResultDto> Results);

/// <summary>Un compte par enfant, créé après contrôle explicite par le secrétariat. Aucun identifiant scolaire n'est un secret d'accès.</summary>
public sealed class ParentPortalService(IAppDbContext db, IWriteGate gate, IAuditLog audit, IPasswordService passwords, ICurrentUser current, AccountService accounts, IClock clock)
{
    public async Task<IReadOnlyList<ParentAccessDto>> ListAsync(Guid studentId, CancellationToken ct)
    {
        await EffectivePermissions.RequireAsync(db, current, Permissions.UsersManage, ct);
        return await db.Users.AsNoTracking().Where(u => u.Role == Role.Parent && u.StudentId == studentId)
            .OrderBy(u => u.DisplayName).Select(u => new ParentAccessDto(u.Id, u.DisplayName, u.UserName, u.IsActive)).ToListAsync(ct);
    }

    public Task<ParentCredentialsDto> IssueAsync(Guid studentId, ParentAuthorizationInput input, CancellationToken ct) => gate.RunAsync(async () =>
    {
        await EffectivePermissions.RequireAsync(db, current, Permissions.UsersManage, ct);
        var name = (input.GuardianName ?? "").Trim();
        var reason = (input.VerificationReason ?? "").Trim();
        if (!input.AuthorityVerified || name.Length is < 3 or > 120 || reason.Length is < 5 or > 300)
            throw new DomainException("parent", "Vérifiez l'identité et l'autorité du responsable avant d'ouvrir un accès. Précisez le contrôle, sans numéro de pièce.");
        var year = await YearContext.CurrentAsync(db, ct);
        if (!await db.Enrollments.AnyAsync(e => e.StudentId == studentId && e.AcademicYearId == year.Id && e.Status == EnrollmentStatus.Actif, ct))
            throw new NotFoundException("Inscription active introuvable.");
        var userName = "parent-" + Guid.NewGuid().ToString("N");
        var code = TeacherAccountService.NewProvisionalCode();
        var parent = new AppUser { Role = Role.Parent, StudentId = studentId, DisplayName = name, UserName = userName,
            NormalizedUserName = TextKey.Normalize(userName), PasswordHash = passwords.Hash(code), MustChangePassword = true };
        db.Users.Add(parent);
        audit.Record("parent.acces.verifie", "Utilisateur", parent.Id.ToString(), "Autorisation parentale vérifiée par le secrétariat.", new { studentId, reason });
        await db.SaveChangesAsync(ct);
        return new ParentCredentialsDto(parent.Id, userName, code);
    }, ct);

    public Task<bool> RevokeAsync(Guid studentId, Guid userId, ParentRevocationInput input, CancellationToken ct) => gate.RunAsync(async () =>
    {
        await EffectivePermissions.RequireAsync(db, current, Permissions.UsersManage, ct);
        var reason = (input.Reason ?? "").Trim();
        if (reason.Length is < 3 or > 300) throw new DomainException("parent", "Motif de révocation obligatoire.");
        var parent = await db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.Role == Role.Parent && u.StudentId == studentId && u.IsActive, ct)
            ?? throw new NotFoundException("Accès parental actif introuvable.");
        parent.IsActive = false;
        parent.SecurityStamp = Guid.NewGuid().ToString("N");
        audit.Record("parent.acces.revoque", "Utilisateur", parent.Id.ToString(), "Autorisation parentale révoquée.", new { studentId, reason });
        await db.SaveChangesAsync(ct);
        return true;
    }, ct);

    public async Task<ParentSummaryDto> MineAsync(CancellationToken ct)
    {
        await EffectivePermissions.RequireAsync(db, current, Permissions.ParentRead, ct);
        var parent = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == current.Id && u.Role == Role.Parent && u.IsActive && !u.MustChangePassword, ct)
            ?? throw new ForbiddenException("Accès parental non autorisé ou code provisoire à modifier.");
        var year = await YearContext.CurrentAsync(db, ct);
        var school = await YearContext.SchoolAsync(db, ct);
        var enrollment = await db.Enrollments.AsNoTracking().Include(e => e.Student).FirstOrDefaultAsync(e => e.StudentId == parent.StudentId &&
            e.AcademicYearId == year.Id && e.Status == EnrollmentStatus.Actif, ct) ?? throw new ForbiddenException("Aucune inscription active autorisée.");
        var data = await accounts.ForEnrollmentAsync(enrollment.Id, null, ct);
        var attendance = await db.Attendance.AsNoTracking().Where(a => a.EnrollmentId == enrollment.Id && a.Date <= clock.Today)
            .OrderByDescending(a => a.Date).Take(60).ToListAsync(ct);
        var results = await (from r in db.DeliberationResults.AsNoTracking()
                       join d in db.DeliberationSessions.AsNoTracking() on r.SessionId equals d.Id
                       where r.EnrollmentId == enrollment.Id && d.AcademicYearId == year.Id && d.PromotionId == enrollment.PromotionId
                             && d.Status == SessionStatus.Cloturee
                       orderby d.Period
                       select new { d.Period, r.Percent, r.Final, r.Mention }).ToListAsync(ct);
        await EffectivePermissions.RequireAsync(db, current, Permissions.ParentRead, ct);
        return new ParentSummaryDto(enrollment.Student!.FullName, year.Label, data.Promotion.Name, school.CurrencySymbol,
            data.Account.TotalNet, data.Account.TotalPaid, data.Account.Balance,
            attendance.Select(a => new ParentAttendanceDto(a.Date, a.Status.ToString())).ToList(),
            results.Select(r => new ParentResultDto(r.Period.ToString(), r.Percent, r.Final.ToString(), r.Mention)).ToList());
    }
}
