namespace Scolia.Application.Dtos;

public sealed record StockItemDto(Guid Id, string Code, string Name, string Unit, int Balance);
public sealed record StockItemCreate(Guid RequestId, string Code, string Name, string Unit);
public sealed record StockMovementInput(Guid RequestId, DateOnly Date, string Kind, int Delta, string Reason);
public sealed record StockMovementDto(Guid Id, DateOnly Date, string Kind, int Delta, int BalanceAfter, string Reason, string? CreatedBy);
public sealed record StockSearchDto(bool CanEdit, DateOnly Today, IReadOnlyList<StockItemDto> Items, bool More);
public sealed record StockHistoryDto(StockItemDto Item, IReadOnlyList<StockMovementDto> Movements, bool More);
