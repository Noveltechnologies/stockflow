using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;

namespace StockFlow.Domain.Setup;

/// <summary>setup.CompanySetting — exactly one row with Id = 1.</summary>
public class CompanySetting : VersionedEntity
{
    public const byte SingletonId = 1;

    public byte Id { get; set; } = SingletonId;
    public string CompanyName { get; set; } = "";
    /// <summary>ISO 4217; locked after first posting.</summary>
    public string CurrencyCode { get; set; } = "USD";
    /// <summary>IANA time zone name; locked after first posting.</summary>
    public string BusinessTimeZone { get; set; } = "UTC";
    public decimal PoApprovalThreshold { get; set; } = 5000m;
    public decimal AdjustmentApprovalThreshold { get; set; } = 1000m;
    public decimal ReceiptTolerancePercent { get; set; }
    public decimal DefaultTaxRatePercent { get; set; }
    public bool LowStockDigestEnabled { get; set; }
    public TimeOnly LowStockDigestTime { get; set; } = new(7, 0);
    public string? LowStockDigestRecipients { get; set; }
    /// <summary>UI addition U4.</summary>
    public string? LogoBlobPath { get; set; }
}

/// <summary>setup.DocumentSequence — next number per document type and business year. PK (DocumentType, Year).</summary>
public class DocumentSequence : VersionedEntity
{
    public DocumentType DocumentType { get; set; }
    public short Year { get; set; }
    public int NextNumber { get; set; } = 1;
}

/// <summary>setup.IdempotencyRecord — stored responses for Idempotency-Key requests, kept 7 days.</summary>
public class IdempotencyRecord
{
    public static readonly TimeSpan RetentionPeriod = TimeSpan.FromDays(7);

    public Guid IdempotencyKey { get; set; }
    public Guid UserId { get; set; }
    public string Endpoint { get; set; } = "";
    /// <summary>SHA-256 of the request body, 64 lower-case hex characters.</summary>
    public string RequestHash { get; set; } = "";
    public short StatusCode { get; set; }
    public string ResponseBody { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}
