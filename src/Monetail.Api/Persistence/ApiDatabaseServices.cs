using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Monetail.Authentication;

namespace Monetail.Api.Persistence;

public static class ApiDatabaseServices
{
    public static void AddApiDatabase(this IServiceCollection services, string connectionString)
    {
        var connection = new SqliteConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(connection.DataSource) || connection.DataSource == ":memory:" || connection.Mode == SqliteOpenMode.Memory || connection.DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("認証DBにはSQLiteファイルを指定してください。", nameof(connectionString));
        connection.Mode = SqliteOpenMode.ReadWrite;

        services.AddApiDatabaseStores(connection);
        services.AddScoped<DatabaseInitializer>();
    }

    internal static void AddApiDatabaseStores(this IServiceCollection services, SqliteConnectionStringBuilder connection)
    {
        connection.ForeignKeys = true;
        var connectionString = connection.ToString();
        services.AddDbContext<AuthDbContext, ApiDbContext>(options => ApiDbContext.Configure(options, connectionString));
        services.AddAuthenticationStores();
    }
}
