using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Monetail.Authentication;

/// <summary>初期の全体管理者作成と、登録リンクの明示的な再発行を行う。</summary>
public sealed class AdminProvisioningService
{
    private readonly AuthDbContext context;
    private readonly UserManager<AuthUser> users;
    private readonly RoleManager<IdentityRole> roles;
    private readonly EnrollmentInvitationService invitations;
    private readonly TimeProvider time;
    private readonly ILogger<AdminProvisioningService> logger;

    internal AdminProvisioningService(AuthDbContext context, UserManager<AuthUser> users,
        RoleManager<IdentityRole> roles, EnrollmentInvitationService invitations,
        TimeProvider time, ILogger<AdminProvisioningService> logger)
    {
        this.context = context;
        this.users = users;
        this.roles = roles;
        this.invitations = invitations;
        this.time = time;
        this.logger = logger;
    }

    /// <summary>最初の管理者とリンクを同時に作成し、再実行では既存アカウントを変更しない。</summary>
    public async Task<IssuedEnrollmentInvitation?> InitializeAdminAsync(CancellationToken token = default)
    {
        // SQLiteの既定の書込トランザクションで、複数接続からの初期作成も直列化する。
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var administrators = await users.GetUsersInRoleAsync(SessionValidator.AdminRole);
        if (administrators.Count > 0)
        {
            logger.LogInformation("初期管理者は作成済みです。日時={OccurredAtUtc} 結果=変更なし", time.GetUtcNow());
            return null;
        }

        var user = new AuthUser();
        user.UserName = user.Id;
        (await users.CreateAsync(user)).RequireSuccess("認証アカウントの保存に失敗しました。");
        if (!await roles.RoleExistsAsync(SessionValidator.AdminRole))
            (await roles.CreateAsync(new IdentityRole(SessionValidator.AdminRole))).RequireSuccess("認証アカウントの保存に失敗しました。");
        (await users.AddToRoleAsync(user, SessionValidator.AdminRole)).RequireSuccess("認証アカウントの保存に失敗しました。");
        var issued = await invitations.IssueAsync(user.Id, EnrollmentCode.InitialAdminPurpose, token);
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        logger.LogInformation("初期管理者を作成しました。認証ID={AuthUserId} 日時={OccurredAtUtc} 結果=成功",
            user.Id, time.GetUtcNow());
        return issued;
    }

    /// <summary>利用停止中・登録待ちの同じアカウントへリンクを再発行する。</summary>
    public Task<IssuedEnrollmentInvitation> IssueEnrollmentInvitationAsync(string authUserId, CancellationToken token = default)
        => IssueAsync(authUserId, recovery: false, token);

    /// <summary>運営者が明示した緊急復旧だけに、従来の10分を維持してリンクを発行する。</summary>
    public Task<IssuedEnrollmentInvitation> IssueRecoveryLinkAsync(string authUserId, CancellationToken token = default)
        => IssueAsync(authUserId, recovery: true, token);

    private async Task<IssuedEnrollmentInvitation> IssueAsync(string authUserId, bool recovery, CancellationToken token)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var (status, user) = await invitations.FindTargetAsync(authUserId, token);
        if (status == EnrollmentTargetStatus.Missing)
            throw new InvalidOperationException("指定したアカウントを確認できません。");
        if (status == EnrollmentTargetStatus.ActiveOrHasPasskeys)
            throw new InvalidOperationException("利用中またはパスキーが残るアカウントです。先に全失効が必要です。");
        if (!recovery && status == EnrollmentTargetStatus.Registered)
            throw new InvalidOperationException("登録済みアカウントの復旧にはissue-recovery-linkを明示してください。");
        if (recovery && status == EnrollmentTargetStatus.Unregistered)
            throw new InvalidOperationException("未登録アカウントにはissue-enrollment-invitationを使用してください。");
        var issued = await invitations.IssueForExistingAsync(user!, recovery, token);
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        logger.LogInformation("登録リンクを発行しました。認証ID={AuthUserId} 復旧={Recovery} 日時={OccurredAtUtc} 結果=成功",
            authUserId, recovery, time.GetUtcNow());
        return issued;
    }
}
