using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SimpleDownloader;

internal static class ProxySettingsStore
{
    public static (string Url, string Token) Load(string path)
    {
        using var data = JsonDocument.Parse(File.ReadAllText(path));
        string url = data.RootElement.GetProperty("url").GetString() ?? "";
        byte[] encrypted = Convert.FromBase64String(data.RootElement.GetProperty("token").GetString() ?? "");
        string token = Encoding.UTF8.GetString(ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser));
        return (url, token);
    }

    public static void Save(string path, string url, string token)
    {
        byte[] encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser);
        string json = JsonSerializer.Serialize(new { url, token = Convert.ToBase64String(encrypted) }, new JsonSerializerOptions { WriteIndented = true });
        string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tempPath, json, new UTF8Encoding(false));
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }
}
