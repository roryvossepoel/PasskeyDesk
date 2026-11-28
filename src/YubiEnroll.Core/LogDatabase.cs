using Microsoft.Data.Sqlite;

namespace YubiEnroll.Core;

internal static class LogDatabase
{
    internal static bool Exists(string directory, string filename)
    {
        if (string.IsNullOrEmpty(directory)) return false;
        try { File.GetAttributes(Path.Combine(directory, filename)); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal static SqliteConnection Open(string directory, string filename, string schema, bool write)
    {
        if (write) AppPreferences.EnsureLogDirectory(directory);
        var path = Path.Combine(directory, filename);
        if (new FileInfo(path).LinkTarget != null) throw new IOException("The log database cannot be a symbolic link.");
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = write ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 2
        }.ToString());
        try
        {
            connection.Open();
            if (write)
            {
                using var setup = connection.CreateCommand();
                setup.CommandText = "PRAGMA secure_delete=ON; " + schema;
                setup.ExecuteNonQuery();
            }
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    // Retention includes today. Drop rows from days at or before today minus the configured period.
    internal static long FirstRetainedTick(int days) => DateTime.UtcNow.Date.AddDays(1 - days).Ticks;
}
