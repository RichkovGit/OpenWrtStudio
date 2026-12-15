using System.IO;
using System.Text;
using OpenWrtStudio.Models;
using OpenWrtStudio.Services;
using OpenWrtStudio.ViewModels;

namespace OpenWrtStudio.Tests;

public sealed class ClientHistoryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private readonly ScriptedSsh _ssh = new() { CurrentProfile = new ConnectionProfile() };
    private const string Phone = "02:00:00:00:00:01";
    private const string Tablet = "02:00:00:00:00:02";

    private static string Batch(string mac) =>
        "===SECTION:WAN_INFO===\n===SECTION:DHCP===\n===SECTION:ARP===\n" +
        "===SECTION:IP_NEIGH===\n192.168.1.12 dev br-lan lladdr " + mac + " REACHABLE\n" +
        "===SECTION:STATIC===\n===SECTION:FIREWALL===\n===SECTION:END===\n";

    private ClientsViewModel Create() =>
        new(new ClientManagerService(_ssh), _ssh, new DeviceHistoryStore(_directory));

    [Fact]
    public async Task OptInPersistsReviewAndSearchWithoutChangingRouter()
    {
        _ssh.OnCommand = _ => (0, Batch(Phone), "");
        var vm = Create();
        await vm.LoadClientsAsync();
        Assert.False(Directory.Exists(_directory));
        Assert.True(vm.CanStartHistory);
        vm.StartHistoryCommand.Execute(null);
        Assert.True(vm.ShowHistory);
        Assert.Equal(0, vm.NewCount);
        var file = Assert.Single(Directory.GetFiles(_directory));
        Assert.DoesNotContain(Phone, Encoding.UTF8.GetString(File.ReadAllBytes(file)));

        _ssh.OnCommand = _ => (0, Batch(Tablet), "");
        await vm.LoadClientsAsync();
        Assert.Equal(1, vm.NewCount);
        Assert.True(Assert.Single(vm.Clients, c => c.IsOnline).IsNewDevice);
        vm.OnlyNew = true;
        vm.SearchQuery = Phone;
        Assert.Empty(vm.VisibleHistory);
        vm.SearchQuery = "00:02";
        var device = Assert.Single(vm.VisibleHistory);
        vm.ToggleReviewCommand.Execute(device);
        Assert.Empty(vm.VisibleHistory);
        Assert.Equal(2, _ssh.Commands.Count);

        var reopened = Create();
        await reopened.LoadClientsAsync();
        Assert.True(reopened.HistoryEnabled);
        Assert.Equal(2, reopened.VisibleHistory.Length);
        Assert.Equal(0, reopened.NewCount);
        _ssh.SetConnected(false);
        Assert.Empty(reopened.VisibleHistory);
        Assert.Empty(reopened.Clients);
        _ssh.CurrentProfile = new ConnectionProfile();
        _ssh.SetConnected(true);
        await reopened.LoadClientsAsync();
        Assert.False(reopened.HistoryEnabled);
        Assert.Empty(reopened.VisibleHistory);
    }

    [Fact]
    public async Task DamagedHistoryIsNotReplacedByABaseline()
    {
        _ssh.OnCommand = _ => (0, Batch(Phone), "");
        var vm = Create();
        await vm.LoadClientsAsync();
        vm.StartHistoryCommand.Execute(null);
        var file = Assert.Single(Directory.GetFiles(_directory));
        File.WriteAllText(file, "damaged");
        await vm.LoadClientsAsync();
        Assert.True(vm.HistoryReadFailed);
        Assert.False(vm.CanStartHistory);
        Assert.Single(vm.Clients);
        vm.StartHistoryCommand.Execute(null);
        Assert.Equal("damaged", File.ReadAllText(file));
    }

    [Fact]
    public async Task ReconnectDuringScanDiscardsLateBatchAndCache()
    {
        var pending = new TaskCompletionSource<(int, string, string)>();
        _ssh.OnCommandAsync = _ => pending.Task;
        var vm = Create();
        var loading = vm.LoadClientsAsync();
        _ssh.CurrentProfile = new ConnectionProfile();
        _ssh.SetConnected(true);
        pending.SetResult((0, Batch(Phone), ""));
        await loading;
        Assert.Empty(vm.Clients);
        _ssh.OnCommandAsync = null;
        _ssh.OnCommand = _ => (0, Batch(Tablet), "");
        await vm.LoadClientsAsync();
        Assert.Equal(Tablet, Assert.Single(vm.Clients).MacAddress);
    }

    [Fact]
    public async Task InterruptedScanPreservesLastSuccessfulSnapshot()
    {
        _ssh.OnCommand = _ => (0, Batch(Phone), "");
        var vm = Create();
        await vm.LoadClientsAsync();
        vm.StartHistoryCommand.Execute(null);
        _ssh.OnCommand = _ => (1, Batch(Tablet).Replace("===SECTION:END===", ""), "timeout");
        await vm.LoadClientsAsync();
        Assert.Contains("Повторите опрос", vm.StatusMessage);
        Assert.Equal(Phone, Assert.Single(vm.Clients).MacAddress);
        Assert.Equal(Phone, Assert.Single(vm.VisibleHistory).Mac);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
