using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Common;
using Scolia.Application.Dtos;
using Scolia.Domain.Common;
using Scolia.Domain.Security;

namespace Scolia.Application.Services;

/// <summary>Accès refusé le temps du verrouillage ; le client affiche le compte à rebours à partir de <see cref="RetryAfterSeconds"/>.</summary>
public sealed class AccountLockedException(string message, int retryAfterSeconds) : DomainException("verrouille", message)
{
    public int RetryAfterSeconds { get; } = retryAfterSeconds;
}

/// <summary>Échecs sur les identifiants inconnus, gardés en mémoire : ils se verrouillent comme les vrais comptes,
/// ce qui empêche de deviner quels identifiants existent.</summary>
public sealed class UnknownLoginTracker
{
    private readonly Dictionary<string, (int Count, DateTime? Until)> entries = new();

    public DateTime? LockedUntil(string key, DateTime now)
    {
        lock (entries) return entries.TryGetValue(key, out var e) && e.Until > now ? e.Until : null;
    }

    /// <summary>Compte un échec et renvoie le nombre d'échecs consécutifs ; au maximum, l'identifiant est verrouillé.</summary>
    public int Fail(string key, DateTime now, DateTime lockUntil, int max)
    {
        lock (entries)
        {
            if (entries.Count > 5000) foreach (var old in entries.Where(x => x.Value.Until is null || x.Value.Until <= now).Select(x => x.Key).ToList()) entries.Remove(old);
            var count = entries.TryGetValue(key, out var e) && (e.Until is null || e.Until > now) ? e.Count + 1 : 1;
            entries[key] = count >= max ? (0, lockUntil) : (count, null);
            return count;
        }
    }
}

public sealed class UserService(IAppDbContext db, IWriteGate gate, IAuditLog audit, IClock clock, IPasswordService passwords, ICurrentUser current, UnknownLoginTracker unknownLogins)
{
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(2);

    private static string LockedMessage(int seconds) =>
        $"Accès verrouillé après {MaxFailedAttempts} tentatives incorrectes. Réessayez dans {(seconds >= 60 ? $"{seconds / 60} min {seconds % 60:00} s" : $"{seconds} s")}.";

    private static string Remaining(int failures) => (MaxFailedAttempts - failures) switch
    {
        1 => " Dernière tentative avant le verrouillage.",
        var n => $" Encore {n} tentatives avant le verrouillage.",
    };

    private static readonly (Role, string)[] RoleLabels =
        [(Role.Secretariat, "Secrétariat"), (Role.Comptabilite, "Comptabilité"), (Role.Promoteur, "Promoteur / Responsable"), (Role.Enseignant, "Enseignant"), (Role.Proviseur, "Proviseur"), (Role.Prefet, "Préfet")];

    public static UserDto ToDto(AppUser u, DateTime now) => new(u.Id, u.UserName, u.DisplayName, u.Role.ToString(), Permissions.Label(u), u.IsActive,
        u.MustChangePassword, u.LastLoginUtc, u.LockoutEndUtc is not null && u.LockoutEndUtc > now, u.StaffMemberId, u.JuryAccess);

    /// <summary>
    /// Un compte enseignant est relié à une fiche du personnel en fonction, et une fiche n'a qu'un compte actif :
    /// l'enseignant n'encode que les cours attribués à cette fiche. Les autres rôles n'ont pas de fiche.
    /// </summary>
    private async Task<Guid?> TeacherLinkAsync(Role role, Guid? staffMemberId, Guid? userId, CancellationToken ct)
    {
        if (!Permissions.IsTeachingRole(role)) return null;
        if (staffMemberId is not { } id) throw new DomainException("staffMemberId", "Choisissez la fiche du personnel de l'enseignant : il n'encodera que les cours qui lui sont attribués.");
        var staff = await db.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new NotFoundException("Fiche du personnel introuvable.");
        if (!staff.IsActive) throw new DomainException("staffMemberId", $"{staff.FullName} n'est plus en fonction : réactivez sa fiche avant de lui ouvrir un compte.");
        if (await db.Users.AnyAsync(u => u.StaffMemberId == id && u.IsActive && u.Id != userId, ct))
            throw new ConflictException($"{staff.FullName} a déjà un compte enseignant actif.");
        return id;
    }

    /// <summary>Authentifie un utilisateur. Message identique pour un identifiant inconnu ou un mot de passe faux.
    /// Les échecs sont enregistrés (transaction validée) avant le refus : le verrouillage est donc effectif.
    /// À la cinquième erreur, l'accès est verrouillé deux minutes, puis rendu sans intervention.</summary>
    public async Task<AppUser> LoginAsync(string userName, string password, CancellationToken ct = default)
    {
        const string invalid = "Identifiant ou mot de passe incorrect.";
        var now = clock.UtcNow;
        var (user, error, lockedUntil) = await gate.RunAsync<(AppUser?, string?, DateTime?)>(async () =>
        {
            var normalized = TextKey.Normalize(userName);
            var found = await db.Users.FirstOrDefaultAsync(u => u.NormalizedUserName == normalized, ct);
            if (found is null || !found.IsActive || Permissions.IsLeadershipRole(found.Role) && !await LeadershipAccountAllowedAsync(found, ct))
            {
                _ = passwords.Hash(password ?? string.Empty); // Même durée qu'une vérification : pas d'énumération des comptes.
                if (unknownLogins.LockedUntil(normalized, now) is { } blocked) return (null, null, blocked);
                var count = unknownLogins.Fail(normalized, now, now + LockoutDuration, MaxFailedAttempts);
                return count >= MaxFailedAttempts ? (null, null, now + LockoutDuration) : (null, invalid + Remaining(count), null);
            }
            if (found.LockoutEndUtc is not null && found.LockoutEndUtc > now) return (null, null, found.LockoutEndUtc);
            if (!passwords.Verify(found.PasswordHash, password ?? string.Empty, out var rehash))
            {
                found.FailedLoginCount++;
                var failures = found.FailedLoginCount;
                audit.Record("connexion.echec", "Utilisateur", found.Id.ToString(), $"Échec de connexion pour {found.UserName} ({failures}/{MaxFailedAttempts}).");
                if (failures >= MaxFailedAttempts)
                {
                    found.LockoutEndUtc = now + LockoutDuration;
                    found.FailedLoginCount = 0;
                    audit.Record("connexion.verrouillage", "Utilisateur", found.Id.ToString(), $"Compte {found.UserName} verrouillé {LockoutDuration.TotalMinutes:0} minutes après {MaxFailedAttempts} échecs.");
                }
                await db.SaveChangesAsync(ct);
                return failures >= MaxFailedAttempts ? (null, null, found.LockoutEndUtc) : (null, invalid + Remaining(failures), null);
            }
            if (rehash) found.PasswordHash = passwords.Hash(password!);
            found.FailedLoginCount = 0;
            found.LockoutEndUtc = null;
            found.LastLoginUtc = now;
            audit.RecordAs(found.DisplayName, "connexion.reussie", "Utilisateur", found.Id.ToString(), $"Connexion de {found.UserName}.");
            await db.SaveChangesAsync(ct);
            return (found, null, null);
        }, ct);
        if (lockedUntil is { } until)
        {
            var seconds = Math.Max(1, (int)Math.Ceiling((until - now).TotalSeconds));
            throw new AccountLockedException(LockedMessage(seconds), seconds);
        }
        if (user is null) throw new DomainException("connexion", error!);
        return user;
    }

    private async Task<string?> InstitutionTypeAsync(CancellationToken ct) =>
        await db.Schools.AsNoTracking().OrderBy(s => s.CreatedAtUtc).Select(s => s.InstitutionType).FirstOrDefaultAsync(ct);

    private async Task<bool> LeadershipAccountAllowedAsync(AppUser user, CancellationToken ct) =>
        Permissions.SupportsLeadership(await InstitutionTypeAsync(ct)) && user.StaffMemberId is { } staff
        && await db.Staff.AsNoTracking().AnyAsync(s => s.Id == staff && s.IsActive, ct);

    private async Task<Role> AssignableRoleAsync(string? value, CancellationToken ct)
    {
        var role = EnumText.Parse(value, "role", RoleLabels);
        return Permissions.IsAssignable(role, await InstitutionTypeAsync(ct)) ? role : throw new DomainException("role",
            "Ce rôle n'est pas autorisé pour le type d'établissement actuel. Les comptes proviseur et préfet sont réservés aux ITM/IEM.");
    }

    public async Task<IReadOnlyList<UserDto>> ListAsync(CancellationToken ct = default) =>
        // Les accès étudiants se gèrent dans Secrétariat › Comptes étudiants, pas avec le personnel.
        (await db.Users.AsNoTracking().Where(u => u.Role != Role.Etudiant && u.Role != Role.Parent).OrderBy(u => u.DisplayName).ToListAsync(ct))
            .Select(u => ToDto(u, clock.UtcNow)).ToList();

    public Task<UserDto> CreateAsync(UserCreate input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var name = (input.UserName ?? string.Empty).Trim().ToLowerInvariant();
        new ValidationBuilder()
            .Require(name.Length is >= 3 and <= 40 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'), "userName",
                "Identifiant de 3 à 40 caractères (lettres, chiffres, point, tiret).")
            .Require(!string.IsNullOrWhiteSpace(input.DisplayName) && input.DisplayName.Length <= 120, "displayName", "Nom affiché obligatoire.")
            .ThrowIfInvalid();
        PasswordPolicy.Validate(input.Password);
        var role = await AssignableRoleAsync(input.Role, ct);
        if (Permissions.IsLeadershipRole(role)) await EffectivePermissions.RequireAsync(db, current, Permissions.UsersManage, ct);
        var normalized = TextKey.Normalize(name);
        if (await db.Users.AnyAsync(u => u.NormalizedUserName == normalized, ct)) throw new ConflictException("Cet identifiant existe déjà.");
        var staffMemberId = await TeacherLinkAsync(role, input.StaffMemberId, null, ct);
        var user = new AppUser
        {
            UserName = name, NormalizedUserName = normalized, DisplayName = input.DisplayName.Trim(), Role = role,
            PasswordHash = passwords.Hash(input.Password), MustChangePassword = true, StaffMemberId = staffMemberId,
            JuryAccess = role == Role.Enseignant && input.JuryAccess,
        };
        db.Users.Add(user);
        audit.Record("utilisateur.cree", "Utilisateur", user.Id.ToString(), $"Compte {name} ({Permissions.Label(user)}) créé.");
        await db.SaveChangesAsync(ct);
        return ToDto(user, clock.UtcNow);
    }, ct);

    public Task<UserDto> UpdateAsync(Guid id, UserUpdate input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("Utilisateur introuvable.");
        if (user.Role is Role.Etudiant or Role.Parent)
            throw new DomainException("role", "Un accès étudiant se gère dans Secrétariat › Comptes étudiants : il ne devient jamais un compte du personnel.");
        var role = await AssignableRoleAsync(input.Role, ct);
        if (Permissions.IsLeadershipRole(role) || Permissions.IsLeadershipRole(user.Role))
            await EffectivePermissions.RequireAsync(db, current, Permissions.UsersManage, ct);
        if (string.IsNullOrWhiteSpace(input.DisplayName)) throw new DomainException("displayName", "Nom affiché obligatoire.");
        // Le secrétariat administre SCOLIA : il en reste toujours au moins un actif.
        if (user.Role == Role.Secretariat && user.IsActive && (role != Role.Secretariat || !input.IsActive))
        {
            var others = await db.Users.CountAsync(u => u.Role == Role.Secretariat && u.IsActive && u.Id != id, ct);
            if (others == 0) throw new DomainException("role", "Au moins un compte secrétariat actif doit être conservé : c'est lui qui administre SCOLIA.");
        }
        if (id == current.Id && !input.IsActive) throw new DomainException("isActive", "Vous ne pouvez pas désactiver votre propre compte.");
        var staffMemberId = !Permissions.IsTeachingRole(role) && role == user.Role
            ? user.StaffMemberId // Le lien du pointage non-enseignant se règle dans Localisation.
            : input.IsActive || !Permissions.IsTeachingRole(role)
                ? await TeacherLinkAsync(role, input.StaffMemberId, id, ct) : input.StaffMemberId ?? user.StaffMemberId;
        if (input.IsActive && staffMemberId is { } linkedStaff && await db.Users.AnyAsync(u =>
                u.IsActive && u.Id != id && u.StaffMemberId == linkedStaff, ct))
            throw new ConflictException("Cette fiche du personnel est déjà reliée à un autre compte actif.");
        var juryAccess = role == Role.Enseignant && input.JuryAccess;
        // Le privilège jury s'accorde ou se retire à tout moment ; les cotes déjà encodées restent dans la base.
        if (juryAccess != user.JuryAccess)
            audit.Record(juryAccess ? "utilisateur.jury.accorde" : "utilisateur.jury.retire", "Utilisateur", id.ToString(),
                $"Privilège jury {(juryAccess ? "accordé à" : "retiré à")} {user.UserName}.");
        var changedSecurity = user.Role != role || user.IsActive != input.IsActive || user.StaffMemberId != staffMemberId || user.JuryAccess != juryAccess;
        user.DisplayName = input.DisplayName.Trim();
        user.Role = role;
        user.IsActive = input.IsActive;
        user.StaffMemberId = staffMemberId;
        user.JuryAccess = juryAccess;
        if (changedSecurity) user.SecurityStamp = Guid.NewGuid().ToString("N");
        audit.Record("utilisateur.modifie", "Utilisateur", id.ToString(), $"Compte {user.UserName} : {Permissions.Label(user)}, {(input.IsActive ? "actif" : "désactivé")}.");
        await db.SaveChangesAsync(ct);
        return ToDto(user, clock.UtcNow);
    }, ct);

    public Task ResetPasswordAsync(Guid id, string newPassword, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        PasswordPolicy.Validate(newPassword);
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("Utilisateur introuvable.");
        user.PasswordHash = passwords.Hash(newPassword);
        user.MustChangePassword = true;
        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        audit.Record("utilisateur.motdepasse", "Utilisateur", id.ToString(), $"Mot de passe de {user.UserName} réinitialisé par l'administrateur.");
        await db.SaveChangesAsync(ct);
        return true;
    }, ct);

    /// <summary>Restauration autorisée seulement après validation d'un code de secours à usage unique.</summary>
    public Task RecoverPasswordAsync(string userName, string newPassword, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        PasswordPolicy.Validate(newPassword);
        var key = TextKey.Normalize(userName ?? string.Empty);
        var account = await db.Users.FirstOrDefaultAsync(u => u.NormalizedUserName == key && u.IsActive, ct)
            ?? throw new DomainException("recuperation", "Le compte demandé ne peut pas être restauré.");
        if (passwords.Verify(account.PasswordHash, newPassword, out _))
            throw new DomainException("newPassword", "Choisissez un nouveau mot de passe différent du précédent.");
        account.PasswordHash = passwords.Hash(newPassword);
        account.MustChangePassword = false;
        account.FailedLoginCount = 0;
        account.LockoutEndUtc = null;
        account.SecurityStamp = Guid.NewGuid().ToString("N");
        audit.Record("utilisateur.recuperation", "Utilisateur", account.Id.ToString(),
            $"Restauration du compte {account.UserName} avec code de secours du serveur.");
        await db.SaveChangesAsync(ct);
        return true;
    }, ct);

    public Task<AppUser> ChangeOwnPasswordAsync(Guid id, PasswordChange input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("Utilisateur introuvable.");
        if (!passwords.Verify(user.PasswordHash, input.CurrentPassword ?? string.Empty, out _)) throw new DomainException("currentPassword", "Mot de passe actuel incorrect.");
        PasswordPolicy.Validate(input.NewPassword);
        if (input.NewPassword == input.CurrentPassword) throw new DomainException("newPassword", "Le nouveau mot de passe doit être différent de l'ancien.");
        user.PasswordHash = passwords.Hash(input.NewPassword);
        user.MustChangePassword = false;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        audit.Record("utilisateur.motdepasse", "Utilisateur", id.ToString(), $"{user.UserName} a changé son mot de passe.");
        await db.SaveChangesAsync(ct);
        return user;
    }, ct);
}

public sealed class AuditService(IAppDbContext db, ICurrentUser current)
{
    // La comptabilité voit les opérations financières uniquement, jamais les cotes, dossiers ou identifiants techniques.
    private bool FullAccess => current.HasPermission(Permissions.UsersManage);
    private IQueryable<AuditEntry> VisibleEntries()
    {
        var q = db.AuditEntries.AsNoTracking();
        if (FullAccess) return q;
        var sponsorship = current.HasPermission(Permissions.SponsorshipManage);
        var payroll = current.HasPermission(Permissions.PayrollManage);
        return q.Where(a => a.Action.StartsWith("paiement.") || a.Action.StartsWith("depense.") || a.Action.StartsWith("caisse.")
            || a.Action.StartsWith("frais.") || (sponsorship && a.Action.StartsWith("priseencharge.")) || (payroll && a.Action.StartsWith("paie.")));
    }

    /// <summary>Export CSV (séparateur point-virgule, comme Excel en français) de toutes les entrées filtrées, dans l'ordre chronologique.</summary>
    public async Task<string> ExportCsvAsync(string? search, string? entityType, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        var q = VisibleEntries();
        if (!string.IsNullOrWhiteSpace(entityType)) q = q.Where(a => a.EntityType == entityType);
        if (from is not null) { var f = from.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc); q = q.Where(a => a.AtUtc >= f); }
        if (to is not null) { var t = to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc); q = q.Where(a => a.AtUtc < t); }
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(a => a.Summary.Contains(search) || a.UserName.Contains(search) || a.Action.Contains(search) || (a.EntityId != null && a.EntityId.Contains(search)));
        var rows = await q.OrderBy(a => a.Id)
            .Select(a => new { a.Id, a.AtUtc, a.UserName, a.Action, a.EntityType, a.EntityId, a.Summary, a.IpAddress })
            .ToListAsync(ct);
        static string Cell(string? value)
        {
            var safe = value ?? string.Empty;
            var first = safe.TrimStart();
            // Une cellule CSV provenant d'un nom ou d'un motif n'est jamais une formule Excel.
            if (safe.StartsWith('\t') || safe.StartsWith('\r') || safe.StartsWith('\n') ||
                (first.Length > 0 && first[0] is '=' or '+' or '-' or '@')) safe = "'" + safe;
            return "\"" + safe.Replace("\"", "\"\"") + "\"";
        }
        var sb = new System.Text.StringBuilder();
        sb.Append("Numéro;Date UTC;Utilisateur;Action;Type;Identifiant;Résumé;Adresse IP\r\n");
        foreach (var r in rows)
            sb.Append(r.Id).Append(';').Append(Cell(r.AtUtc.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture))).Append(';')
              .Append(Cell(r.UserName)).Append(';').Append(Cell(r.Action)).Append(';').Append(Cell(r.EntityType)).Append(';')
              .Append(Cell(r.EntityId)).Append(';').Append(Cell(r.Summary)).Append(';').Append(Cell(FullAccess ? r.IpAddress : null)).Append("\r\n");
        return sb.ToString();
    }

    public async Task<PagedResult<AuditDto>> ListAsync(string? search, string? entityType, DateOnly? from, DateOnly? to, int page, int pageSize, CancellationToken ct = default)
    {
        var q = VisibleEntries();
        if (!string.IsNullOrWhiteSpace(entityType)) q = q.Where(a => a.EntityType == entityType);
        if (from is not null) { var f = from.Value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc); q = q.Where(a => a.AtUtc >= f); }
        if (to is not null) { var t = to.Value.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc); q = q.Where(a => a.AtUtc < t); }
        if (!string.IsNullOrWhiteSpace(search)) q = q.Where(a => a.Summary.Contains(search) || a.UserName.Contains(search) || a.Action.Contains(search) || (a.EntityId != null && a.EntityId.Contains(search)));
        var total = await q.CountAsync(ct);
        pageSize = Math.Clamp(pageSize, 1, 500);
        page = Math.Max(1, page);
        var fullAccess = FullAccess;
        var items = await q.OrderByDescending(a => a.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .Select(a => new AuditDto(a.Id, a.AtUtc, a.UserName, a.Action, a.EntityType, a.EntityId, a.Summary, fullAccess ? a.IpAddress : null)).ToListAsync(ct);
        return new PagedResult<AuditDto>(items, total, page, pageSize);
    }

    /// <summary>Recalcule toute la chaîne d'empreintes : détecte une modification ou suppression d'entrée.</summary>
    public async Task<AuditVerification> VerifyAsync(CancellationToken ct = default)
    {
        var previous = string.Empty;
        long count = 0;
        long lastId = 0;
        await foreach (var entry in db.AuditEntries.AsNoTracking().OrderBy(a => a.Id).AsAsyncEnumerable().WithCancellation(ct))
        {
            count++;
            if (entry.PreviousHash != previous || entry.ComputeHash() != entry.Hash)
                return new AuditVerification(false, count, entry.Id, $"Rupture détectée à l'entrée n° {entry.Id} : le journal a été modifié en dehors de l'application.");
            if (lastId != 0 && entry.Id != lastId + 1)
                return new AuditVerification(false, count, entry.Id, $"Entrée(s) manquante(s) avant le n° {entry.Id}.");
            previous = entry.Hash;
            lastId = entry.Id;
        }
        return new AuditVerification(true, count, null, $"Journal intègre : {count} entrée(s) vérifiée(s).");
    }
}

public sealed class SearchService(IAppDbContext db)
{
    public async Task<IReadOnlyList<SearchHit>> SearchAsync(string? text, bool includeReceipts, CancellationToken ct = default)
    {
        var terms = TextKey.Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) return [];
        var students = db.Students.AsNoTracking().AsQueryable();
        foreach (var term in terms)
        {
            var t = term;
            // Nom, ou code anonyme actif d'une inscription de l'apprenant.
            students = students.Where(s => s.SearchText.Contains(t) || db.AnonymousCodes.Any(c => c.IsActive && c.Code.Contains(t)
                && db.Enrollments.Any(e => e.Id == c.EnrollmentId && e.StudentId == s.Id)));
        }
        var found = await students.OrderBy(s => s.LastName).Take(8).ToListAsync(ct);
        var foundIds = found.Select(s => s.Id).ToList();
        var latest = (await db.Enrollments.AsNoTracking().Where(e => foundIds.Contains(e.StudentId))
                .Select(e => new { e.StudentId, e.Id, e.EnrolledOn }).ToListAsync(ct))
            .GroupBy(e => e.StudentId).ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.EnrolledOn).First().Id);
        var codes = await AnonymousDisplay.CodesAsync(db, latest.Values, ct);
        var hits = found.Select(s =>
        {
            var code = latest.TryGetValue(s.Id, out var enrollment) ? AnonymousDisplay.Of(codes, enrollment) : AnonymousDisplay.Pending;
            return new SearchHit("Apprenant", s.FullName, string.IsNullOrWhiteSpace(code) ? "" : $"Matricule {code}", $"/apprenants/{s.Id}");
        }).ToList();
        if (!includeReceipts) return hits;
        var number = string.Join(' ', terms);
        var receipts = await db.Receipts.AsNoTracking().Where(r => r.Number.Contains(number)).OrderByDescending(r => r.Date).Take(5)
            .Select(r => new { r.Id, r.Number, r.Date, r.Amount }).ToListAsync(ct);
        hits.AddRange(receipts.Select(r => new SearchHit("Reçu", r.Number, $"{r.Date:dd/MM/yyyy} · {Scolia.Domain.Finance.Money.Number(r.Amount)}", $"/paiements/recus/{r.Id}")));
        return hits;
    }
}
