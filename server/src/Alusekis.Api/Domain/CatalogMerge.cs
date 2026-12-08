namespace Alusekis.Api.Domain;

/// <summary>
/// A duplicate that was merged into another product or store. The row is also what allows the
/// database to move price entries from <see cref="SourceId"/> to <see cref="TargetId"/>: without it
/// a price entry can never change its product or store. Who did it is in the audit log.
/// </summary>
public class CatalogMerge
{
    public long Id { get; set; }

    /// <summary>"Product" or "Store".</summary>
    public required string EntityType { get; set; }

    public long SourceId { get; set; }

    public long TargetId { get; set; }

    public int MovedPrices { get; set; }

    public DateTime MergedAt { get; set; }
}
