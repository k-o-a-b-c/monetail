using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Monetail.Windows.Authentication;

[SupportedOSPlatform("windows")]
internal sealed class DpapiDataProtector(string applicationIdentifier) : IDataProtector
{
    private readonly byte[] entropy = Encoding.UTF8.GetBytes(applicationIdentifier);

    public byte[] Protect(byte[] plaintext) =>
        ProtectedData.Protect(plaintext, entropy, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] ciphertext) =>
        ProtectedData.Unprotect(ciphertext, entropy, DataProtectionScope.CurrentUser);
}
