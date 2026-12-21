using Microsoft.AspNetCore.Identity;
using Monetail.Authentication;
using Xunit;

namespace Monetail.Api.Tests;

public sealed class PasskeyNamingTests
{
    public static TheoryData<string, string> Known => new()
    {
        { "ea9b8d66-4d01-1d21-3ce4-b6b48cb575d4", "Google パスワード マネージャー" },
        { "bada5566-a7aa-401f-bd96-45619a55120d", "1Password" },
        { "08987058-cadc-4b81-b6e1-30de50dcbe96", "Windows Hello" },
        { "9ddd1817-af5a-4672-a2b9-3e3dd95000a9", "Windows Hello" },
        { "6028b017-b1d4-4c02-b4b3-afcdafc96bb2", "Windows Hello" },
        { "d548826e-79b4-db40-a3d8-11116f7e8349", "Bitwarden" },
        { "531126d6-e717-415c-9320-3d9aa6981239", "Dashlane" },
        { "fbfc3007-154e-4ecc-8c0b-6e020557d7bd", "Apple パスワード" },
        { "dd4ec289-e01d-41c9-bb89-70fa845d4bf2", "iCloud キーチェーン（管理対象）" }
    };

    [Theory, MemberData(nameof(Known))]
    public void KnownNetworkOrderAaguidsHaveExpectedNames(string aaguid, string expected) =>
        Assert.Equal(expected, Name(Convert.FromHexString(aaguid.Replace("-", ""))));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bada5566a7aa401fbd9645619a5512")]
    [InlineData("bada5566a7aa401fbd9645619a55120d00")]
    [InlineData("00000000000000000000000000000000")]
    [InlineData("07070707070707070707070707070707")]
    [InlineData("6655dabaaaa71f40bd9645619a55120d")]
    public void MissingOrUnknownAaguidUsesTheGenericName(string? aaguid) =>
        Assert.Equal("パスキー", Name(aaguid is null ? null : Convert.FromHexString(aaguid)));

    private static string Name(byte[]? aaguid) => PasskeyNames.ForVerifiedRegistration(
        new UserPasskeyInfo([1], [2], DateTimeOffset.UnixEpoch, 0, [], true, false, false, [], [])
        {
            Aaguid = aaguid
        });
}
