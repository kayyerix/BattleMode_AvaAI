using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace BattleMode.Services;

/// <summary>Token disimpan terenkripsi (Windows DPAPI): hanya akun Windows ini yang bisa membacanya.</summary>
public static class SecretStore
{
    private static string PathOf(string name) => Path.Combine(ConfigurationService.DataDirectory, name + ".bin");

    public static void Save(string name, string value)
    {
        Directory.CreateDirectory(ConfigurationService.DataDirectory);
        File.WriteAllBytes(PathOf(name), ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser));
    }

    public static string? Load(string name)
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(PathOf(name)), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is IOException or CryptographicException or UnauthorizedAccessException) { return null; }
    }

    public static void Delete(string name)
    {
        if (File.Exists(PathOf(name))) File.Delete(PathOf(name));
    }
}
