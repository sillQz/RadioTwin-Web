using System.Text.Json;
using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed class PcbEcoTransaction
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTime CreatedAt { get; init; } = DateTime.Now;
    public string BeforeSnapshot { get; init; } = "";
    public string AfterSnapshot { get; init; } = "";
    public PcbEcoResult Result { get; init; } = new(0, 0, 0, 0, 0, 0, [], []);
    public bool IsRolledBack { get; set; }
    public override string ToString() =>
        $"{CreatedAt:HH:mm:ss} · {(IsRolledBack ? "ОТКАЧЕНА" : "ПРИМЕНЕНА")} · {Result}";
}

public sealed class PcbEcoTransactionService
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };
    private readonly PcbEcoService _eco = new();

    public PcbEcoTransaction Apply(SchematicDocument schematic, PcbDocument pcb, string? variantId = null)
    {
        var before = Serialize(pcb);
        var result = _eco.Synchronize(schematic, pcb, variantId);
        return new PcbEcoTransaction
        {
            BeforeSnapshot = before,
            AfterSnapshot = Serialize(pcb),
            Result = result
        };
    }

    public bool TryRollback(PcbEcoTransaction transaction, PcbDocument current,
        out PcbDocument restored, out string reason)
    {
        restored = current;
        if (transaction.IsRolledBack)
        {
            reason = "Транзакция уже была отменена.";
            return false;
        }
        if (!string.Equals(Serialize(current), transaction.AfterSnapshot, StringComparison.Ordinal))
        {
            reason = "После ECO плата была изменена. Автоматический откат заблокирован, чтобы не потерять новую работу.";
            return false;
        }
        restored = JsonSerializer.Deserialize<PcbDocument>(transaction.BeforeSnapshot, Options) ?? new PcbDocument();
        transaction.IsRolledBack = true;
        reason = "Состояние PCB до ECO восстановлено полностью.";
        return true;
    }

    private static string Serialize(PcbDocument pcb) => JsonSerializer.Serialize(pcb, Options);
}
