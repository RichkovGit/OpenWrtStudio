using OpenWrtStudio.Models;
using OpenWrtStudio.Services;
using Xunit;

namespace OpenWrtStudio.Core.Tests;

public class DeviceHistoryTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;

    private static NetworkClient Client(string mac, string name = "Phone", bool online = true) =>
        new() { MacAddress = mac, Hostname = name, IsOnline = online, IpAddress = "192.168.1.20" };

    [Fact]
    public void BaselineOnlyIncludesOnlineUnicastClients()
    {
        var devices = DeviceHistory.Observe(null, [
            Client("02:AA:BB:CC:DD:01"), Client("02:aa:bb:cc:dd:02", online: false),
            Client("00:00:00:00:00:00"), Client("FF:FF:FF:FF:FF:FF"),
            Client("01:00:5e:00:00:01"), Client("not a MAC")
        ], Start);
        var known = Assert.Single(devices);
        Assert.False(known.IsNew);
        Assert.Equal("02:AA:BB:CC:DD:01", known.Mac);
    }

    [Fact]
    public void NewMacStaysPendingWhenGoneAndAfterReturnUntilReviewed()
    {
        var history = DeviceHistory.Observe(null, [Client("02:00:00:00:00:01")], Start);
        var added = Client("02:00:00:00:00:02", "Laptop");
        var first = Start.AddMinutes(1);
        var scan = DeviceHistory.Observe(history, [added], first);
        var missing = DeviceHistory.Observe(scan, [], Start.AddMinutes(2));
        var pending = Assert.Single(missing, d => d.IsNew);
        Assert.Equal(first, pending.LastSeen);
        Assert.True(pending.Matches("lapTOP"));
        Assert.True(pending.Matches("1.20"));
        Assert.True(pending.Matches("00:02"));
        var reviewed = missing.Select(d => d with { IsNew = false });
        var next = DeviceHistory.Observe(reviewed, [added], Start.AddMinutes(3));
        Assert.DoesNotContain(next, d => d.IsNew);
        Assert.Equal(first, next.Single(d => d.Mac == added.MacAddress).FirstSeen);
    }

    [Fact]
    public void SameMacWithNewNameAndAddressUpdatesInPlaceAndOfflineDoesNotAdvanceTime()
    {
        var history = DeviceHistory.Observe(null, [Client("aa:bb:cc:dd:ee:12")], Start);
        var moved = Client("AA-BB-CC-DD-EE-12", "Renamed");
        moved.IpAddress = "192.168.1.77";
        var scan = DeviceHistory.Observe(history, [moved], Start.AddDays(1));
        moved.IsOnline = false;
        var device = Assert.Single(DeviceHistory.Observe(scan, [moved], Start.AddDays(2)));
        Assert.Equal("Renamed", device.Name);
        Assert.Equal("192.168.1.77", device.Ip);
        Assert.Equal(Start, device.FirstSeen);
        Assert.Equal(Start.AddDays(1), device.LastSeen);
        Assert.False(device.IsNew);
    }

    [Fact]
    public void ProfilesAndEndpointsAreIsolatedAcrossRenamesAndPasswordChanges()
    {
        var router = new ConnectionProfile { Host = "Router.LAN" };
        var first = DeviceHistory.RouterKey(router);
        router.Name = "Home";
        router.Host = "router.lan";
        router.Password = "changed";
        Assert.Equal(first, DeviceHistory.RouterKey(router));
        Assert.NotEqual(first, DeviceHistory.RouterKey(new ConnectionProfile { Host = router.Host }));
        router.Port++;
        Assert.NotEqual(first, DeviceHistory.RouterKey(router));
        router.Port--;
        router.Host = "another-router";
        Assert.NotEqual(first, DeviceHistory.RouterKey(router));
    }

    [Fact]
    public void OnlyMostRecentThousandAreRetained()
    {
        var history = Enumerable.Range(0, 1000).Select(i =>
            new DeviceSighting($"02:00:00:00:{i / 256:X2}:{i % 256:X2}", "Host", "", "LAN",
                Start, Start.AddMinutes(i), false));
        var scan = DeviceHistory.Observe(history, [Client("02:11:22:33:44:55")], Start.AddDays(1));
        Assert.Equal(1000, scan.Length);
        Assert.DoesNotContain(scan, d => d.LastSeen == Start);
        Assert.True(scan.First().IsNew);
    }
}
