using Scolia.Domain.Common;

namespace Scolia.Domain.Finance;

/// <summary>Stock matériel de l'établissement, sans incidence sur les écritures financières.</summary>
public sealed class StockItem : Entity
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public int Balance { get; set; }
}

/// <summary>Historique append-only ; toute correction est un nouveau mouvement.</summary>
public sealed class StockMovement : Entity
{
    public Guid StockItemId { get; set; }
    public DateOnly Date { get; set; }
    public string Kind { get; set; } = string.Empty;
    public int Delta { get; set; }
    public int BalanceAfter { get; set; }
    public string Reason { get; set; } = string.Empty;
}
