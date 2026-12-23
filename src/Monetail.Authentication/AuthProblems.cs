using Microsoft.AspNetCore.WebUtilities;

namespace Monetail.Authentication;

internal static class AuthProblems
{
    internal static IResult Create(int status, string detail, string? field = null) => field is null
        ? Results.Problem(type: "about:blank", title: ReasonPhrases.GetReasonPhrase(status), statusCode: status, detail: detail)
        : Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [detail] },
            type: "about:blank", title: ReasonPhrases.GetReasonPhrase(status), statusCode: status, detail: detail);

    internal static IResult InvalidInput() => Create(400, "入力内容を確認してやり直してください。");

    internal static IResult ToResponse(this PasskeyResult result, string detail) => result.Status switch
    {
        PasskeyStatus.Invalid => AuthProblems.Create(400, detail),
        PasskeyStatus.Forbidden => AuthProblems.Create(403, detail),
        PasskeyStatus.LimitReached => AuthProblems.Create(409,
            FormattableString.Invariant($"パスキーは{PasskeyManagementService.MaximumPasskeys}個まで登録できます。")),
        _ => result.Options is null ? Results.NoContent() : Results.Content(result.Options, "application/json")
    };
}

internal static class AuthText
{
    internal static string? Normalize(string? value)
    {
        if (value is null) return null;
        // DEC-383の改行のうち、標準のReplaceLineEndingsが扱わない垂直タブも除去する。
        var normalized = value.ReplaceLineEndings("").Replace("\v", "").Trim();
        return normalized.Length == 0 ? null : normalized;
    }
}
