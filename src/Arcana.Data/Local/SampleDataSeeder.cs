namespace Arcana.Data.Local;

/// <summary>
/// Writes the demo customers, products and orders a brand new installation starts with.
/// </summary>
public interface SampleDataSeeder  // NOSONAR
{
    /// <summary>
    /// Adds the sample data. The caller decides whether the database may receive it.
    /// </summary>
    Task SeedAsync(CancellationToken cancellationToken = default);
}
