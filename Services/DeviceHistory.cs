using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OpenWrtStudio.Models;

namespace OpenWrtStudio.Services;

public sealed record DeviceSighting(string Mac, string Name, string Ip, string Band,
    DateTimeOffset FirstSeen, DateTimeOffset LastSeen, bool IsNew)
{
    public string FirstSeenText => FirstSeen.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
    public string LastSeenText => LastSeen.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
    public string ReviewAction => IsNew ? "Знакомое" : "Вернуть в новые";

    public bool Matches(string query) =>
        Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Ip.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Mac.Contains(query, StringComparison.OrdinalIgnoreCase);
}

public static class DeviceHistory
{
    // Use the profile AND endpoint: editing a profile can point it at a different router.
    public static string RouterKey(ConnectionProfile profile)
    {
        var scope = $"{profile.Id}\n{profile.Host.Trim().ToLowerInvariant()}\n{profile.Port}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
    }

    public static string? NormalizeMac(string address)
    {
        var mac = address.Trim().Replace('-', ':').ToUpperInvariant();
        if (!Regex.IsMatch(mac, @"\A[0-9A-F][02468ACE](:[0-9A-F]{2}){5}\z") ||
            mac == "00:00:00:00:00:00") return null;
        return mac;
    }

    // A null history represents the first, explicitly requested baseline.
    public static DeviceSighting[] Observe(IEnumerable<DeviceSighting>? history,
        IEnumerable<NetworkClient> clients, DateTimeOffset now)
    {
        var records = (history ?? []).ToDictionary(d => d.Mac);
        foreach (var client in clients)
        {
            if (!client.IsOnline || NormalizeMac(client.MacAddress) is not { } mac) continue;
            records.TryGetValue(mac, out var previous);
            var ip = client.IpAddress;
            if (string.IsNullOrWhiteSpace(ip) || ip == "N/A") ip = previous?.Ip ?? "—";
            records[mac] = new DeviceSighting(mac, client.DisplayName, ip, client.Band,
                previous?.FirstSeen ?? now, now, previous?.IsNew ?? (history != null));
        }
        return records.Values.OrderByDescending(d => d.LastSeen).ThenBy(d => d.Mac)
            .Take(1000).ToArray();
    }
}
