using Hell.Backend.Database;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;

namespace Hell.Backend.Tests;

public static class TestHelpers
{
    /// <summary>
    /// Creates a <see cref="HellDbContext"/> backed by a unique in-memory SQLite database.
    /// The returned connection must remain open for the lifetime of the context;
    /// dispose both the context and the connection when done.
    /// </summary>
    public static (HellDbContext Context, SqliteConnection Connection) CreateInMemoryDbContext()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        DbContextOptions<HellDbContext> options = new DbContextOptionsBuilder<HellDbContext>()
            .UseSqlite(connection)
            .Options;

        var context = new HellDbContext(options);
        context.Database.EnsureCreated();

        return (context, connection);
    }

    /// <summary>
    /// Returns a mocked <see cref="ILogger{T}"/> instance using Moq.
    /// </summary>
    public static ILogger<T> CreateMockLogger<T>() where T : class
    {
        return new Mock<ILogger<T>>().Object;
    }
}