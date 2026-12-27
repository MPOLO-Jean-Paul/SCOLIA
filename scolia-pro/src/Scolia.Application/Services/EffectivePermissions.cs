using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Domain.Common;
using Scolia.Domain.Security;

namespace Scolia.Application.Services;

/// <summary>Contrôle les droits persistés au moment de l'écriture, après l'attente éventuelle du verrou.</summary>
public static class EffectivePermissions
{
    public static async Task<bool> AllowsAsync(IAppDbContext db, ICurrentUser current, string permission, CancellationToken ct)
    {
        if (!current.HasPermission(permission) || current.Id is not { } id) return false;
        var actor = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id && u.IsActive, ct);
        if (actor is null || current.SecurityStamp is { } stamp && actor.SecurityStamp != stamp) return false;
        var school = await db.Schools.AsNoTracking().OrderBy(s => s.CreatedAtUtc)
            .Select(s => new { s.ManagementMode, s.InstitutionType }).FirstOrDefaultAsync(ct);
        if (Permissions.IsLeadershipRole(actor.Role) && (!Permissions.SupportsLeadership(school?.InstitutionType)
            || actor.StaffMemberId is not { } staff || !await db.Staff.AsNoTracking().AnyAsync(s => s.Id == staff && s.IsActive, ct)))
            return false;
        return Permissions.For(actor, school?.ManagementMode ?? Scolia.Domain.School.SchoolManagementMode.Mixte, school?.InstitutionType).Contains(permission);
    }

    public static async Task RequireAsync(IAppDbContext db, ICurrentUser current, string permission, CancellationToken ct)
    {
        if (!await AllowsAsync(db, current, permission, ct))
            throw new ForbiddenException("Cette opération n'est pas autorisée avec les droits actuels du compte. Reconnectez-vous pour les actualiser.");
    }
}
