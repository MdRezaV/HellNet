using Microsoft.Data.Sqlite;

namespace Hell.Backend.Database;

public static class DbConnection
{
    private static string _connectionString = "";

    internal static void SetConnectionString(string connectionString)
    {
        _connectionString = connectionString;
    }

    public static SqliteConnection Create()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }
}