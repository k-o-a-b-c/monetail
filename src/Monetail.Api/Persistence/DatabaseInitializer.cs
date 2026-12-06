using System.Data;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Monetail.Authentication;
using Monetail.Api.Features.Monetail.Taxes;
using OpenIddict.EntityFrameworkCore.Models;

namespace Monetail.Api.Persistence;

/// <summary>空の新規API用DBだけを作成し、既存ファイルには検証以外の操作をしない。</summary>
public sealed class DatabaseInitializer(ApiDbContext context)
{
    private static readonly ConcurrentDictionary<IModel, Lazy<Task<Dictionary<string, string>>>> schemas = new();

    public async Task InitializeAsync(CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var settings = new SqliteConnectionStringBuilder(context.Database.GetConnectionString()) { Pooling = false };
        var path = Path.GetFullPath(settings.DataSource);
        if (!Directory.Exists(Path.GetDirectoryName(path)))
            throw new DirectoryNotFoundException("API用DBの親ディレクトリを用意してください。");

        try
        {
            if (File.Exists(path))
            {
                settings.Mode = SqliteOpenMode.ReadOnly;
                await using var probe = new SqliteConnection(settings.ToString());
                await probe.OpenAsync(token);
                if ((await ReadSchemaAsync(probe, null, token)).Count != 0)
                {
                    await ValidateAsync(context, probe, null, strict: true, token);
                    return;
                }
            }

            settings.Mode = SqliteOpenMode.ReadWriteCreate;
            await CreateIfEmptyAsync(settings.ToString(), token);
        }
        catch (SqliteException) when (token.IsCancellationRequested)
        {
            // SQLiteのロック待ちがプロバイダーのタイムアウトで戻った場合も取消を優先する。
            token.ThrowIfCancellationRequested();
            throw;
        }
    }

    private async Task CreateIfEmptyAsync(string connectionString, CancellationToken token)
    {
        var original = context.Database.GetConnectionString();
        context.Database.SetConnectionString(connectionString);
        var connection = (SqliteConnection)context.Database.GetDbConnection();
        try
        {
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();

            command.CommandText = "PRAGMA journal_mode";
            if (!IsWal(await command.ExecuteScalarAsync(token)))
            {
                // 通常モードで排他を取得する。先に排他モードにすると、競合に負けた接続が
                // 共有ロックを保持し、先行接続の排他取得を妨げることがある。
                command.CommandText = "BEGIN EXCLUSIVE";
                await command.ExecuteNonQueryAsync(token);
                var empty = (await ReadSchemaAsync(connection, null, token)).Count == 0;
                if (!empty)
                    await ValidateAsync(context, connection, null, strict: true, token);

                // 先行する初期化が、待機中にWALへの切替を済ませた場合がある。
                command.CommandText = "PRAGMA journal_mode";
                var enableWal = empty && !IsWal(await command.ExecuteScalarAsync(token));
                if (enableWal)
                {
                    // トランザクション外でのWAL設定とDDL確定まで、取得済みロックを保持する。
                    command.CommandText = "PRAGMA locking_mode=EXCLUSIVE";
                    await command.ExecuteNonQueryAsync(token);
                }

                command.CommandText = "COMMIT";
                await command.ExecuteNonQueryAsync(token);
                if (!empty)
                    return;

                if (enableWal)
                {
                    command.CommandText = "PRAGMA journal_mode=WAL";
                    if (!IsWal(await command.ExecuteScalarAsync(token)))
                        throw new InvalidOperationException("API用DBのWALを有効にできませんでした。");
                }
            }

            // WAL設定済みの空DBは、読取接続を閉じさせず通常の書込ロックで再初期化できる。
            await using var transaction = await context.Database.BeginTransactionAsync(token);
            if ((await ReadSchemaAsync(connection, transaction.GetDbTransaction(), token)).Count == 0)
                await context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(token);
            await ValidateAsync(context, connection, transaction.GetDbTransaction(), strict: true, token);
            token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(token);
        }
        finally
        {
            await connection.CloseAsync();
            context.Database.SetConnectionString(original);
        }
    }

    private static bool IsWal(object? mode) =>
        mode is string name && string.Equals(name, "wal", StringComparison.OrdinalIgnoreCase);

    /// <summary>HTTP待受け前に、読取専用接続で既存DBの構造と初期マスタを確認する。</summary>
    public static async Task ValidateStartupAsync(ApiDbContext database, CancellationToken token = default)
    {
        var settings = new SqliteConnectionStringBuilder(database.Database.GetConnectionString())
        {
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        };
        await using var connection = new SqliteConnection(settings.ToString());
        await connection.OpenAsync(token);
        await ValidateAsync(database, connection, transaction: null, strict: false, token);
    }

    /// <summary>管理操作は現在の必須構造を検証するだけで、DBを作成・更新しない。</summary>
    public static async Task EnsureReadyAsync(ApiDbContext database, CancellationToken token = default)
    {
        var connection = (SqliteConnection)database.Database.GetDbConnection();
        var opened = connection.State != ConnectionState.Open;
        if (opened) await connection.OpenAsync(token);
        try { await ValidateAsync(database, connection, database.Database.CurrentTransaction?.GetDbTransaction(), strict: false, token); }
        finally { if (opened) await connection.CloseAsync(); }
    }

    private static async Task ValidateAsync(ApiDbContext database, SqliteConnection connection, DbTransaction? transaction, bool strict, CancellationToken token)
    {
        var actual = await ReadSchemaAsync(connection, transaction, token);
        var model = database.GetService<IDesignTimeModel>().Model;
        var expected = await schemas.GetOrAdd(model, value => new(() => ExpectedSchemaAsync(value))).Value.WaitAsync(token);
        // 2-Cより前の認証DBは旧IDのまま書き込めないよう、通常起動でも廃止表で識別して拒否する。
        if (actual.ContainsKey("table:auth_self_registration_completions") ||
            expected.Any(row => !actual.TryGetValue(row.Key, out var sql) || sql != row.Value) ||
            strict && actual.Count != expected.Count)
            throw new InvalidOperationException("現在のAPI用DB構造と一致しません。新規DBにinitialize-dbを実行してください。既存DBは変更していません。");
        await ValidateInitialDataAsync(model, connection, transaction, token);
        if (strict)
        {
            await using var command = connection.CreateCommand(); command.Transaction = (SqliteTransaction?)transaction;
            command.CommandText = "PRAGMA foreign_key_check";
            await using var reader = await command.ExecuteReaderAsync(token);
            if (await reader.ReadAsync(token))
                throw new InvalidOperationException("API用DBの参照整合性が壊れています。DBは変更していません。");
        }
    }

    private static async Task ValidateInitialDataAsync(IModel model, SqliteConnection connection, DbTransaction? transaction, CancellationToken token)
    {
        // 期待値は既存のHasDataから取得する。運用データ・更新トークン・表示名を固定しない。
        var taxes = model.FindEntityType(typeof(TaxCategory))!.GetSeedData()
            .ToDictionary(row => (string)row[nameof(TaxCategory.Code)]!, row => (string)row[nameof(TaxCategory.Name)]!, StringComparer.Ordinal);
        await using var command = connection.CreateCommand(); command.Transaction = (SqliteTransaction?)transaction;
        command.CommandText = "SELECT code,name FROM tax_categories";
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            var count = 0;
            while (await reader.ReadAsync(token))
            {
                if (reader.GetValue(0) is not string code || reader.GetValue(1) is not string name ||
                    !taxes.TryGetValue(code, out var expectedName) || name != expectedName)
                    throw new InvalidOperationException("税区分の初期マスタが定義と一致しません。DBは変更していません。");
                count++;
            }
            if (count != taxes.Count) throw new InvalidOperationException("税区分の初期マスタが不足しています。DBは変更していません。");
        }
        var client = model.FindEntityType(typeof(OpenIddictEntityFrameworkCoreApplication))!.GetSeedData()
            .Single(row => Equals(row[nameof(OpenIddictEntityFrameworkCoreApplication.ClientId)], DesktopOAuthModel.ClientId));
        string[] scalarFields = ["ClientId", "ClientType", "ApplicationType", "ConsentType", "ClientSecret", "JsonWebKeySet", "Settings"];
        string[] setFields = ["RedirectUris", "PostLogoutRedirectUris", "Permissions", "Requirements"];
        var fields = scalarFields.Concat(setFields).ToArray();
        command.CommandText = $"SELECT {string.Join(",", fields.Select(field => $"\"{field}\""))} FROM OpenIddictApplications WHERE Id=$id";
        command.Parameters.AddWithValue("$id", client[nameof(OpenIddictEntityFrameworkCoreApplication.Id)]!);
        await using var application = await command.ExecuteReaderAsync(token);
        if (!await application.ReadAsync(token)) throw InvalidClient();
        for (var i = 0; i < fields.Length; i++)
        {
            var value = application.GetValue(i);
            if (value is not (DBNull or string)) throw InvalidClient();
            var actual = value as string; client.TryGetValue(fields[i], out var seeded); var expected = seeded as string;
            if (i < scalarFields.Length ? !string.Equals(actual, expected, StringComparison.Ordinal) : !SameStringSet(actual, expected))
                throw InvalidClient();
        }
    }

    private static InvalidOperationException InvalidClient() =>
        new("Windows OAuth公開クライアントの固定設定が定義と一致しません。DBは変更していません。");

    private static bool SameStringSet(string? actual, string? expected)
    {
        static HashSet<string>? Read(string? value)
        {
            if (value is null) return new(StringComparer.Ordinal);
            using var json = JsonDocument.Parse(value);
            if (json.RootElement.ValueKind != JsonValueKind.Array) return null;
            var items = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in json.RootElement.EnumerateArray())
                if (item.ValueKind != JsonValueKind.String) return null;
                else items.Add(item.GetString()!);
            return items;
        }
        try { return Read(actual) is { } values && Read(expected) is { } reference && values.SetEquals(reference); }
        catch (JsonException) { return false; }
    }

    private static async Task<Dictionary<string, string>> ExpectedSchemaAsync(IModel model)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True;Pooling=False");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApiDbContext>().UseSqlite(connection).UseModel(model);
        await using var expected = new ApiDbContext(options.Options);
        await expected.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
        return await ReadSchemaAsync(connection, null, CancellationToken.None);
    }

    private static async Task<Dictionary<string, string>> ReadSchemaAsync(SqliteConnection connection, DbTransaction? transaction, CancellationToken token)
    {
        await using var command = connection.CreateCommand(); command.Transaction = (SqliteTransaction?)transaction;
        command.CommandText = "SELECT type,name,sql FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*' AND sql IS NOT NULL ORDER BY type,name";
        await using var reader = await command.ExecuteReaderAsync(token);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(token)) result.Add(reader.GetString(0) + ":" + reader.GetString(1), reader.GetString(2).Trim());
        return result;
    }
}
