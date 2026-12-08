namespace Alusekis.Api.Domain;

public class Product
{
    public long Id { get; set; }

    public required string Name { get; set; }

    /// <summary>
    /// Lookup key, see <see cref="TextNormalizer.NormalizeName"/>.
    /// (NormalizedName, VolumeMl) is unique.
    /// </summary>
    public required string NormalizedName { get; set; }

    /// <summary>Volume in whole millilitres, <see cref="DomainLimits.MinVolumeMl"/>..<see cref="DomainLimits.MaxVolumeMl"/>.</summary>
    public int VolumeMl { get; set; }

    public string? Brand { get; set; }

    public long? CreatedByUserId { get; set; }

    public User? CreatedBy { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// Set when an administrator archived the product: it is no longer listed and takes no new
    /// prices, but its price history stays.
    /// </summary>
    public DateTime? ArchivedAt { get; set; }

    /// <summary>Concurrency token, increased by every administrator change.</summary>
    public long Version { get; set; }

    public List<PriceEntry> PriceEntries { get; set; } = [];
}
