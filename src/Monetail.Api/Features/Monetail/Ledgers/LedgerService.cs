using Monetail.Domain.Ledgers;
using Monetail.Domain.Masters;
using Microsoft.EntityFrameworkCore;
using Monetail.Api.Features.Monetail.Balances;
using Monetail.Authentication;
using Monetail.Api.Persistence;
using Monetail.Api.Features.Monetail.Operations;
using Monetail.Api.Features.Monetail.PaymentMemos;
using Monetail.Api.Features.Monetail.Receipts;
using Monetail.Api.Features.Monetail.Transfers;

namespace Monetail.Api.Features.Monetail.Ledgers;

/// <summary>家計簿名と現在の自分の役割・更新版・本人対応を返す。</summary>
public sealed record LedgerResponse(Guid LedgerId, string Name, string Role, Guid Revision, Guid? MyPersonId);
public sealed record LedgerListResponse(LedgerResponse[] Ledgers, Guid OrderRevision);

/// <summary>家計簿作成の成功・再送・競合を区別する。</summary>
public enum LedgerCreationStatus { Created, Replayed, Conflict, NotFound }

/// <summary>作成結果と、公開できる場合だけ家計簿情報を保持する。</summary>
public sealed record LedgerCreationResult(LedgerCreationStatus Status, LedgerListResponse? Response = null, Guid? CreatedId = null);

/// <summary>家計簿を原子的に作成し、現在の参加範囲だけを参照する。</summary>
public sealed class LedgerService(ApiDbContext context, TimeProvider time, ILogger<LedgerService> logger)
{
    /// <summary>指定された家計簿を開く。</summary>
    public Task<LedgerResponse?> OpenAsync(Guid ledgerId, CurrentSession current, CancellationToken token) =>
        OpenCoreAsync(ledgerId, current, token);

    /// <summary>記録されたIDの取得と開く処理を、同じ要求・トランザクションで行う。</summary>
    public Task<LedgerResponse?> OpenLastAsync(CurrentSession current, CancellationToken token) =>
        OpenCoreAsync(null, current, token);

    private async Task<LedgerResponse?> OpenCoreAsync(Guid? ledgerId, CurrentSession current, CancellationToken token)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        ledgerId ??= await context.Set<LedgerAccountState>().AsNoTracking()
            .Where(row => row.AuthUserId == current.AuthUserId)
            .Select(row => row.LastOpenedLedgerId).SingleOrDefaultAsync(token);
        if (ledgerId is null) return null;
        var ledger = await VisibleLedgers(current, ledgerId).SingleOrDefaultAsync(token);
        if (ledger is null) return null;
        var state = await AccountStateAsync(current.AuthUserId, token);
        state.LastOpenedLedgerId = ledgerId.Value;
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return ledger;
    }

    private async Task<LedgerAccountState> AccountStateAsync(string accountId, CancellationToken token)
    {
        var state = await context.Set<LedgerAccountState>().SingleOrDefaultAsync(row => row.AuthUserId == accountId, token);
        if (state is not null)
            return state;
        state = new LedgerAccountState { AuthUserId = accountId, OrderRevision = Guid.NewGuid() };
        context.Add(state);
        return state;
    }

    // 参加行・順位版は呼出元の書込トランザクション内で確定する。
    internal async Task AppendMembershipAsync(LedgerMember member, CancellationToken token)
    {
        var last = await context.Set<LedgerMember>().Where(row => row.AuthUserId == member.AuthUserId)
            .MaxAsync(row => (int?)row.DisplayOrder, token);
        if (last == int.MaxValue)
            throw LedgerPayload.Bad("表示順の上限に達しています。");
        member.DisplayOrder = (last ?? -1) + 1;
        context.Add(member);
        await AdvanceOrderAsync(member.AuthUserId, token);
    }

    internal async Task AdvanceOrderAsync(string accountId, CancellationToken token)
    {
        var state = await AccountStateAsync(accountId, token);
        state.OrderRevision = Guid.NewGuid();
    }

    public async Task<LedgerListResponse> ListAsync(CurrentSession current, CancellationToken token)
    {
        var existing = await ReadListAsync(current.AuthUserId, token);
        if (existing is not null)
            return existing;

        // 初期化だけをSQLiteの書込トランザクションで直列化する。
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        await AccountStateAsync(current.AuthUserId, token);
        await context.SaveChangesAsync(token);
        var list = await RequireListAsync(current.AuthUserId, token);
        await transaction.CommitAsync(token);
        return list;
    }

    /// <summary>本人の全参加家計簿の並び順だけを原子的に保存する。</summary>
    public async Task<LedgerListResponse> SaveOrderAsync(Guid revision, IReadOnlyList<Guid> ids, CurrentSession current, CancellationToken token)
    {
        var accountId = current.AuthUserId;
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var state = await AccountStateAsync(accountId, token);
        if (state.OrderRevision != revision)
        {
            // 初めて必要になった管理行はここで確定し、次の一覧GETで同じ順序版を返せるようにする。
            await context.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            throw new LedgerApiFault(409, "revision_conflict", "家計簿の並び順が変更されています。");
        }

        var memberships = context.Set<LedgerMember>().Where(row => row.AuthUserId == accountId);
        var rows = await memberships.OrderBy(row => row.DisplayOrder).ThenBy(row => row.LedgerId)
            .Select(row => new StoredPosition(row.LedgerId, row.DisplayOrder)).ToArrayAsync(token);
        var decision = MasterOrder.Evaluate(rows.Select(row => row.Id).ToArray(), ids);
        if (decision == MasterOrderDecision.Invalid)
            throw LedgerPayload.Bad("現在の全家計簿を重複なく指定してください。", "ledgerIds");

        if (decision == MasterOrderDecision.Changed)
        {
            await StoredPosition.UpdateChangedAsync(rows, ids, (key, position) => memberships.Where(row => row.LedgerId == key)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.DisplayOrder, position), token));
            state.OrderRevision = Guid.NewGuid();
        }

        await context.SaveChangesAsync(token);
        var response = await RequireListAsync(accountId, token);
        await transaction.CommitAsync(token);
        return response;
    }

    // 入力解析前の基本認可と書込トランザクション内の認可に共用する。
    internal async Task<LedgerResponse> RequireAdminAsync(Guid ledgerId, CurrentSession current, CancellationToken token)
    {
        var row = await VisibleLedgers(current, ledgerId).SingleOrDefaultAsync(token)
            ?? throw new LedgerApiFault(404, "not_found", "対象が見つからないか、この家計簿に参加していません。");
        if (row.Role != nameof(LedgerRole.Admin))
            throw new LedgerApiFault(403, "forbidden", "この操作を行う権限がありません。");
        return row;
    }

    /// <summary>現在の管理権限・対象行版を確認し、家計簿名だけを原子的に更新する。</summary>
    public async Task<LedgerListResponse> RenameAsync(Guid ledgerId, Guid revision, string? name, CurrentSession current, CancellationToken token)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var latest = await RequireAdminAsync(ledgerId, current, token);
        if (latest.Revision != revision)
            throw new LedgerApiFault(409, "revision_conflict", "ほかの操作で家計簿が変更されています。");

        if (name is not null && name != latest.Name)
        {
            var ledger = await context.Set<Ledger>().SingleAsync(row => row.Id == ledgerId, token);
            ledger.Name = name;
            ledger.Revision = Guid.NewGuid();
            await context.SaveChangesAsync(token);
        }

        var response = await RequireListAsync(current.AuthUserId, token);
        await transaction.CommitAsync(token);
        return response;
    }

    /// <summary>管理権限・行版・業務記録の有無を照合し、家計簿とその管理データだけを削除する。</summary>
    internal async Task<LedgerListResponse> DeleteAsync(Guid ledgerId, BusinessDeleteInput input, CurrentSession current, CancellationToken token)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var ledger = await RequireAdminAsync(ledgerId, current, token);
        var revision = input.RequireRevision();
        if (ledger.Revision != revision)
            throw new LedgerApiFault(409, "revision_conflict", "ほかの操作で家計簿が変更されています。");

        if (await context.Set<LedgerReceipt>().AnyAsync(row => row.LedgerId == ledgerId, token) ||
            await context.Set<LedgerTransfer>().AnyAsync(row => row.LedgerId == ledgerId, token) ||
            await context.Set<LedgerBalance>().AnyAsync(row => row.LedgerId == ledgerId, token) ||
            await context.Set<LedgerPaymentMemo>().AnyAsync(row => row.LedgerId == ledgerId, token))
            throw new LedgerApiFault(409, "referenced", "業務記録がある家計簿は削除できません。");

        var members = context.Set<LedgerMember>().Where(row => row.LedgerId == ledgerId);
        var states = context.Set<LedgerAccountState>();
        // 参加行の追加時に生成した管理行は、最後の家計簿がなくなっても残す。
        var affected = await states.Where(state => members.Any(member => member.AuthUserId == state.AuthUserId)).ToArrayAsync(token);
        foreach (var state in affected)
            state.OrderRevision = Guid.NewGuid();
        await context.SaveChangesAsync(token);

        // すでに参加していないアカウントの最終選択にも、対象IDが残る場合がある。
        await states.Where(state => state.LastOpenedLedgerId == ledgerId)
            .ExecuteUpdateAsync(set => set.SetProperty(state => state.LastOpenedLedgerId, (Guid?)null), token);
        await context.Set<LedgerInvitation>().Where(row => row.LedgerId == ledgerId).ExecuteDeleteAsync(token);
        await members.ExecuteDeleteAsync(token);
        await context.Set<LedgerPaymentMethod>().Where(row => row.LedgerId == ledgerId).ExecuteDeleteAsync(token);
        await context.Set<LedgerPerson>().Where(row => row.LedgerId == ledgerId).ExecuteDeleteAsync(token);
        await context.Set<LedgerCategory>().Where(row => row.LedgerId == ledgerId).ExecuteDeleteAsync(token);
        var deleted = await context.Set<Ledger>().Where(row => row.Id == ledgerId && row.Revision == revision).ExecuteDeleteAsync(token);
        if (deleted != 1)
            throw new InvalidOperationException("家計簿を削除できませんでした。");

        var response = await RequireListAsync(current.AuthUserId, token);
        await transaction.CommitAsync(token);
        return response;
    }

    private async Task<LedgerListResponse> RequireListAsync(string accountId, CancellationToken token) =>
        await ReadListAsync(accountId, token)
        ?? throw new InvalidOperationException("家計簿一覧の順序版が保存されていません。");

    // 一つのSELECTで一覧と順序版を取得する。
    private Task<LedgerListResponse?> ReadListAsync(string accountId, CancellationToken token) =>
        (from state in context.Set<LedgerAccountState>().AsNoTracking()
         where state.AuthUserId == accountId
         select new LedgerListResponse(
             (from member in context.Set<LedgerMember>()
              join ledger in context.Set<Ledger>() on member.LedgerId equals ledger.Id
              where member.AuthUserId == state.AuthUserId
              orderby member.DisplayOrder, ledger.Id
              select new LedgerResponse(ledger.Id, ledger.Name, member.Role.ToString(), ledger.Revision, member.PersonId)).ToArray(),
             state.OrderRevision)).AsSingleQuery().SingleOrDefaultAsync(token);

    /// <summary>作成・作成者の参加・作成要求・一覧順序版を原子的に保存する。</summary>
    public async Task<LedgerCreationResult> CreateAsync(string name, Guid requestId, CurrentSession current, CancellationToken token)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var key = requestId;
        var hash = OperationRequest.Hash(name);
        var previous = await context.Set<OperationRequest>().AsNoTracking()
            .SingleOrDefaultAsync(row => row.RequestId == key, token);
        if (previous is not null)
        {
            if (!previous.Matches("ledger.create", current.AuthUserId, hash))
                return new(LedgerCreationStatus.Conflict);
            var list = await ReadListAsync(current.AuthUserId, token);
            if (list is null || !list.Ledgers.Any(row => row.LedgerId == previous.ResultId)) return new(LedgerCreationStatus.NotFound);
            await transaction.CommitAsync(token);
            return new(LedgerCreationStatus.Replayed, list);
        }
        var now = time.GetUtcNow().UtcDateTime;
        var ledger = new Ledger
        {
            Id = Guid.NewGuid(), Name = name, CreatedByAuthUserId = current.AuthUserId,
            CreatedAtUtc = now, Revision = Guid.NewGuid()
        };
        context.Add(ledger);
        await AppendMembershipAsync(new LedgerMember
        {
            LedgerId = ledger.Id, AuthUserId = current.AuthUserId, Role = LedgerRole.Admin,
            JoinedAtUtc = now, Revision = Guid.NewGuid()
        }, token);
        context.Add(new OperationRequest
        {
            RequestId = key, ActorAuthUserId = current.AuthUserId, ResultId = ledger.Id,
            OperationType = "ledger.create", RequestHash = hash, CreatedAtUtc = now
        });
        await context.SaveChangesAsync(token);
        var response = await RequireListAsync(current.AuthUserId, token);
        // 作成者が有効な管理者の家計簿だけを確定する。
        if (!response.Ledgers.Any(row => row.LedgerId == ledger.Id && row.Role == nameof(LedgerRole.Admin)))
            throw new InvalidOperationException("家計簿の作成者の参加状態を確認できません。");
        await transaction.CommitAsync(token);
        logger.LogInformation("家計簿を作成しました。実行者={ActorId} 家計簿ID={LedgerId} 日時={OccurredAtUtc}",
            current.AuthUserId, ledger.Id, now);
        return new(LedgerCreationStatus.Created, response, ledger.Id);
    }

    /// <summary>現在のアカウントが参加する家計簿を選ぶ。</summary>
    public IQueryable<LedgerResponse> VisibleLedgers(CurrentSession current, Guid? ledgerId = null) =>
        from member in context.Set<LedgerMember>().AsNoTracking()
        join ledger in context.Set<Ledger>().AsNoTracking() on member.LedgerId equals ledger.Id
        where member.AuthUserId == current.AuthUserId && (ledgerId == null || ledger.Id == ledgerId)
        select new LedgerResponse(ledger.Id, ledger.Name, member.Role.ToString(), ledger.Revision, member.PersonId);
}
