namespace FinCore.Api.Application;

/// <summary>Bound from the <c>Ledger</c> configuration section.</summary>
public sealed class LedgerOptions
{
    public const string SectionName = "Ledger";

    /// <summary>
    /// Flat fee in minor units charged on a transfer between two customers, credited to the fee
    /// account. Zero by default; the deployed demo runs with a small fee so the multi-line
    /// posting is visible in a statement.
    /// </summary>
    public long TransferFeeMinor { get; set; }

    public string FeeAccountCode { get; set; } = "SYS-FEES";

    public string SettlementAccountCode { get; set; } = "SYS-SETTLEMENT";
}
