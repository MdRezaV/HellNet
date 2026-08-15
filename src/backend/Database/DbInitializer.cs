using System.Data.Common;
using Hell.Backend;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Database;

public static class DbInitializer
{
    private const int SchemaVersion = 25;

    public static void Initialize(IConfiguration configuration, IServiceCollection services)
    {
        string dbPath = configuration["Database:Path"] ?? AppPaths.DatabasePath;
        var connectionString = $"Data Source={dbPath}";

        services.AddDbContext<HellDbContext>(options =>
        {
            options.UseSqlite(connectionString,
                sqlite => { sqlite.MigrationsAssembly(typeof(HellDbContext).Assembly.FullName); });
        });
    }

    public static void EnsureCreated(HellDbContext context)
    {
        context.Database.OpenConnection();

        int storedVersion;
        using (DbCommand cmd = context.Database.GetDbConnection().CreateCommand())
        {
            cmd.CommandText = "PRAGMA user_version;";
            storedVersion = Convert.ToInt32(cmd.ExecuteScalar());
        }

        if (storedVersion != SchemaVersion)
        {
            context.Database.CloseConnection();
            context.Database.EnsureDeleted();
            context.Database.OpenConnection();
        }

        using (DbCommand cmd = context.Database.GetDbConnection().CreateCommand())
        {
            cmd.CommandText = "PRAGMA journal_mode = WAL;";
            cmd.ExecuteNonQuery();

            cmd.CommandText = "PRAGMA foreign_keys = ON;";
            cmd.ExecuteNonQuery();

            cmd.CommandText = "PRAGMA busy_timeout = 5000;";
            cmd.ExecuteNonQuery();

            cmd.CommandText = $"PRAGMA user_version = {SchemaVersion};";
            cmd.ExecuteNonQuery();
        }

        context.Database.CloseConnection();
        context.Database.EnsureCreated();
    }
}