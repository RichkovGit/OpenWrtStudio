using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpenWrtStudio.Services;

internal sealed class DeviceHistoryStore
{
    private readonly string _directory;

    public DeviceHistoryStore(string? directory = null)
    {
        _directory = directory ?? Path.Combine(ProfileService.GetStorageDirectory(), "DeviceHistory");
    }

    private string FileName(string key) => Path.Combine(_directory, key + ".dat");

    public DeviceSighting[]? Read(string key)
    {
        var file = FileName(key);
        if (!File.Exists(file)) return null;
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file), Convert.FromHexString(key),
            DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<DeviceSighting[]>(bytes) ?? throw new InvalidDataException();
    }

    public void Save(string key, DeviceSighting[] records)
    {
        var data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(records,
            new JsonSerializerOptions { IgnoreReadOnlyProperties = true }),
            Convert.FromHexString(key), DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(_directory);
        var file = FileName(key);
        var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, data);
            File.Move(temp, file, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    public void Delete(string key) => File.Delete(FileName(key));
}
