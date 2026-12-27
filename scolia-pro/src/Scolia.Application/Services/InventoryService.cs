using Microsoft.EntityFrameworkCore;
using Scolia.Application.Abstractions;
using Scolia.Application.Dtos;
using Scolia.Domain.Common;
using Scolia.Domain.Finance;
using Scolia.Domain.Security;

namespace Scolia.Application.Services;

/// <summary>Registre indépendant des reçus et dépenses. Droits du circuit comptable en vigueur.</summary>
public sealed class InventoryService(IAppDbContext db, IWriteGate gate, IAuditLog audit, ICurrentUser user, IClock clock)
{
    private const int Limit = 1_000_000_000;

    private static StockItemDto Item(StockItem x) => new(x.Id, x.Code, x.Name, x.Unit, x.Balance);
    private static StockMovementDto Movement(StockMovement x) => new(x.Id, x.Date, x.Kind, x.Delta, x.BalanceAfter, x.Reason, x.CreatedBy);

    public async Task<StockSearchDto> SearchAsync(string? q, CancellationToken ct = default)
    {
        await EffectivePermissions.RequireAsync(db, user, Permissions.PaymentsRead, ct);
        var query = (q ?? "").Trim().ToUpperInvariant();
        if (query.Length > 100) throw new DomainException("recherche", "Recherche limitée à 100 caractères.");
        var rows = await db.StockItems.AsNoTracking()
            .Where(x => query == "" || x.Code.Contains(query) || x.Name.ToUpper().Contains(query))
            .OrderBy(x => x.Code).Take(51).ToListAsync(ct);
        return new StockSearchDto(await EffectivePermissions.AllowsAsync(db, user, Permissions.ExpensesWrite, ct),
            clock.Today, rows.Take(50).Select(Item).ToList(), rows.Count > 50);
    }

    public async Task<StockHistoryDto> HistoryAsync(Guid id, DateOnly? from, DateOnly? to, CancellationToken ct = default)
    {
        await EffectivePermissions.RequireAsync(db, user, Permissions.PaymentsRead, ct);
        if (from is { } f && to is { } t && f > t) throw new DomainException("periode", "Période invalide.");
        var item = await db.StockItems.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException("Article introuvable.");
        var rows = await db.StockMovements.AsNoTracking()
            .Where(x => x.StockItemId == id && (!from.HasValue || x.Date >= from.Value) && (!to.HasValue || x.Date <= to.Value))
            .OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id).Take(101).ToListAsync(ct);
        return new StockHistoryDto(Item(item), rows.Take(100).Select(Movement).ToList(), rows.Count > 100);
    }

    public Task<StockItemDto> CreateAsync(StockItemCreate input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        await EffectivePermissions.RequireAsync(db, user, Permissions.ExpensesWrite, ct);
        var code = (input.Code ?? "").Trim().ToUpperInvariant();
        var name = (input.Name ?? "").Trim();
        var unit = (input.Unit ?? "").Trim();
        if (input.RequestId == Guid.Empty || code.Length is < 1 or > 32 ||
            code.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_') ||
            name.Length is < 1 or > 100 || unit.Length is < 1 or > 32)
            throw new DomainException("article", "Indiquez un code alphanumérique (32 caractères), une désignation et une unité.");
        var existing = await db.StockItems.FirstOrDefaultAsync(x => x.Id == input.RequestId, ct);
        if (existing is not null)
        {
            if (existing.Code == code && existing.Name == name && existing.Unit == unit) return Item(existing);
            throw new ConflictException("Cette opération a déjà été utilisée.");
        }
        if (await db.StockItems.AnyAsync(x => x.Code == code, ct)) throw new ConflictException("Ce code existe déjà.");
        var item = new StockItem { Id = input.RequestId, Code = code, Name = name, Unit = unit };
        db.StockItems.Add(item);
        audit.Record("stock.article.cree", "Stock", item.Id.ToString(), $"Article {code} créé.");
        await db.SaveChangesAsync(ct);
        return Item(item);
    }, ct);

    public Task<StockMovementDto> MoveAsync(Guid id, StockMovementInput input, CancellationToken ct = default) => gate.RunAsync(async () =>
    {
        await EffectivePermissions.RequireAsync(db, user, Permissions.ExpensesWrite, ct);
        var reason = (input.Reason ?? "").Trim();
        var kind = input.Kind;
        if (input.RequestId == Guid.Empty || reason.Length is < 5 or > 250 ||
            input.Delta is 0 or > Limit or < -Limit ||
            !(kind == "Entree" && input.Delta > 0 || kind == "Sortie" && input.Delta < 0 || kind == "Correction"))
            throw new DomainException("mouvement", "Précisez le type, la quantité signée et le motif (5 à 250 caractères).");
        var existing = await db.StockMovements.AsNoTracking().FirstOrDefaultAsync(x => x.Id == input.RequestId, ct);
        if (existing is not null)
        {
            if (existing.StockItemId == id && existing.Kind == kind && existing.Date == input.Date &&
                existing.Delta == input.Delta && existing.Reason == reason) return Movement(existing);
            throw new ConflictException("Cette opération a déjà été utilisée.");
        }
        // Les mouvements sont datés du poste serveur ; une correction historique n'altère pas les lignes antérieures.
        if (input.Date != clock.Today) throw new DomainException("date", "Actualisez la date du jour avant d'enregistrer.");
        var item = await db.StockItems.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("Article introuvable.");
        var balance = (long)item.Balance + input.Delta;
        if (balance is < 0 or > Limit) throw new DomainException("stock", "Stock insuffisant ou quantité maximale dépassée.");
        item.Balance = (int)balance;
        var movement = new StockMovement { Id = input.RequestId, StockItemId = id, Date = input.Date,
            Kind = kind, Delta = input.Delta, Reason = reason, BalanceAfter = item.Balance };
        db.StockMovements.Add(movement);
        audit.Record("stock.mouvement", "Stock", id.ToString(), $"{item.Code} · {kind} {input.Delta} · stock {item.Balance} · {reason}.");
        await db.SaveChangesAsync(ct);
        return Movement(movement);
    }, ct);
}
