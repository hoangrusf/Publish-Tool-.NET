using System.Security.Cryptography;
using System.Text;

namespace ToolPublish;

/// <summary>Mã hóa mật khẩu bằng Windows DPAPI: chỉ user Windows hiện tại trên máy này giải mã được.</summary>
internal static class SecretProtector
{
    public static string Protect(string value) => value.Length == 0 ? ""
        : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));

    /// <returns>null nếu không giải mã được (ví dụ settings chép từ máy hoặc user khác).</returns>
    public static string? Unprotect(string value)
    {
        if (value.Length == 0) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
    }
}
