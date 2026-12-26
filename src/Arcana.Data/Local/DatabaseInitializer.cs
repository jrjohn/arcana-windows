namespace Arcana.Data.Local;

/// <summary>
/// Prepares the local database when the application starts. Never deletes the database.
/// </summary>
public interface DatabaseInitializer  // NOSONAR
{
    /// <summary>
    /// Creates the database or applies the pending migrations, then adds the sample data if the
    /// database has no rows at all.
    /// </summary>
    /// <exception cref="DatabaseInitializationException">
    /// The database could not be opened or updated. Its data is as it was before the call.
    /// </exception>
    Task InitializeAsync(CancellationToken cancellationToken = default);
}
