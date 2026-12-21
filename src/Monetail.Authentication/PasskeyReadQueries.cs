using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.Json;
using StandardPasskeyStore = Microsoft.AspNetCore.Identity.EntityFrameworkCore.UserStore<
    Monetail.Authentication.AuthUser, Microsoft.AspNetCore.Identity.IdentityRole,
    Monetail.Authentication.AuthDbContext, string, Microsoft.AspNetCore.Identity.IdentityUserClaim<string>,
    Microsoft.AspNetCore.Identity.IdentityUserRole<string>, Microsoft.AspNetCore.Identity.IdentityUserLogin<string>,
    Microsoft.AspNetCore.Identity.IdentityUserToken<string>, Microsoft.AspNetCore.Identity.IdentityRoleClaim<string>,
    Microsoft.AspNetCore.Identity.IdentityUserPasskey<string>>;

namespace Monetail.Authentication;

/// <summary>表示と件数判定で必要なパスキーの保存値だけを、標準SQLiteストアから読む。</summary>
internal sealed class PasskeyReadQueries(AuthDbContext context, UserManager<AuthUser> users, IUserStore<AuthUser> store)
{
    // ホスト独自のストアやマネージャーの動作を迂回しない。
    private bool UsesStandardStore => context.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite" &&
        users.GetType() == typeof(UserManager<AuthUser>) &&
        store is StandardPasskeyStore standard && store.GetType() == typeof(StandardPasskeyStore) &&
        ReferenceEquals(standard.Context, context);

    internal async Task<int> CountAsync(AuthUser user, CancellationToken token) => UsesStandardStore
        ? await context.UserPasskeys.CountAsync(key => key.UserId == user.Id, token)
        : (await users.GetPasskeysAsync(user)).Count;

    internal async Task<bool> AnyAsync(AuthUser user, CancellationToken token) => UsesStandardStore
        ? await context.UserPasskeys.AnyAsync(key => key.UserId == user.Id, token)
        : (await users.GetPasskeysAsync(user)).Count != 0;

    internal async Task<PasskeySummary[]> ListAsync(AuthUser user, CancellationToken token)
    {
        var summaries = UsesStandardStore && StandardDateReader() is { } dateReader
            ? await ReadMetadataAsync(user, dateReader, token)
            : (await users.GetPasskeysAsync(user)).Select(key => Summarize(key.CredentialId, key.Name, key.CreatedAt));
        return summaries.OrderBy(key => key.CreatedAtUtc).ThenBy(key => key.Id, StringComparer.Ordinal).ToArray();
    }

    private JsonValueReaderWriter? StandardDateReader()
    {
        var entity = context.Model.FindEntityType(typeof(IdentityUserPasskey<string>));
        var table = StoreObjectIdentifier.Table("AspNetUserPasskeys", schema: null);
        if (entity is null || entity.GetTableName() != table.Name || entity.GetSchema() is not null ||
            entity.BaseType is not null || entity.GetDerivedTypes().Any() || entity.GetDeclaredQueryFilters().Count != 0)
            return null;

        // SQLで取得する一覧でも、ホスト固有モデルのマッピング・フィルター・変換は迂回しない。
        var id = entity.FindProperty(nameof(IdentityUserPasskey<string>.CredentialId));
        var owner = entity.FindProperty(nameof(IdentityUserPasskey<string>.UserId));
        var data = entity.FindComplexProperty(nameof(IdentityUserPasskey<string>.Data))?.ComplexType;
        if (data is null || data.GetContainerColumnName(table) != "Data")
            return null;

        var name = data.FindProperty(nameof(IdentityPasskeyData.Name));
        var created = data.FindProperty(nameof(IdentityPasskeyData.CreatedAt));
        return id?.GetColumnName(table) == "CredentialId" && id.GetValueConverter() is null &&
            owner?.GetColumnName(table) == "UserId" && owner.GetValueConverter() is null &&
            name?.GetJsonPropertyName() == "Name" && name.GetValueConverter() is null &&
            created?.GetJsonPropertyName() == "CreatedAt" && created.GetValueConverter() is null
                ? created.GetTypeMapping().JsonValueReaderWriter : null;
    }

    private async Task<PasskeySummary[]> ReadMetadataAsync(AuthUser user, JsonValueReaderWriter dateReader, CancellationToken token)
    {
        try
        {
            // JSONの型を維持し、日時はIdentityのSQLiteマッピングと同じ読み取りで復元する。
            var rows = await context.Database.SqlQuery<StoredMetadata>($"""
                SELECT CASE WHEN typeof("CredentialId") = 'blob' THEN "CredentialId" END AS "CredentialId",
                       "Data" -> 'Name' AS "Name",
                       "Data" -> 'CreatedAt' AS "CreatedAt"
                FROM "AspNetUserPasskeys"
                WHERE "UserId" = {user.Id}
                """).ToListAsync(token);
            return rows.Select(key => Summarize(key.CredentialId,
                key.Name is null ? null : JsonSerializer.Deserialize<string>(key.Name),
                key.CreatedAt is null or "null" ? null : (DateTimeOffset)dateReader.FromJsonString(key.CreatedAt))).ToArray();
        }
        catch (Exception exception) when (exception is JsonException or FormatException or OverflowException)
        {
            throw new InvalidOperationException("保存済みのパスキー一覧情報が不正です。", exception);
        }
    }

    private static PasskeySummary Summarize(byte[]? id, string? name, DateTimeOffset? createdAt)
    {
        if (id is not { Length: >= 1 and <= 1024 } || string.IsNullOrWhiteSpace(name) || createdAt is null)
            throw new InvalidOperationException("保存済みのパスキー一覧情報が不正です。");
        return new PasskeySummary(WebEncoders.Base64UrlEncode(id), name, createdAt.Value.ToUniversalTime());
    }

    private sealed class StoredMetadata
    {
        public byte[]? CredentialId { get; init; }
        public string? Name { get; init; }
        public string? CreatedAt { get; init; }
    }
}
