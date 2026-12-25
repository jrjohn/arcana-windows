namespace Arcana.Data.Local;

/// <summary>
/// The local database could not be prepared. The message is written for the end user.
/// </summary>
public class DatabaseInitializationException : Exception
{
    public string DatabasePath { get; }

    public DatabaseInitializationException(string databasePath, string reason, Exception? innerException = null)
        : base(
            $"The database could not be opened or updated, so the application did not start.\n\n" +
            $"Reason: {reason}\n\n" +
            $"Your data has not been deleted. It is in:\n{databasePath}",
            innerException)
    {
        DatabasePath = databasePath;
    }
}
