using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenWrtStudio.Models;
using OpenWrtStudio.Services;

namespace OpenWrtStudio.ViewModels;

public partial class ClientsViewModel : ObservableObject
{
    private readonly IClientManagerService _clientManager;
    private readonly ISshService _ssh;
    private readonly DeviceHistoryStore _store;
    private DeviceSighting[]? _history;
    private string? _loadedKey;
    private int _generation;

    [ObservableProperty] private bool _historyEnabled;
    [ObservableProperty] private bool _showHistory;
    [ObservableProperty] private bool _onlyNew;
    [ObservableProperty] private bool _historyReadFailed;
    [ObservableProperty] private string _historyError = "";
    [ObservableProperty] private int _newCount;
    [ObservableProperty] private DeviceSighting[] _visibleHistory = [];

    public bool CanStartHistory => _loadedKey != null && !HistoryReadFailed && OnlineCount > 0;

    private string? CurrentKey => _ssh.IsConnected && _ssh.CurrentProfile is { } profile
        ? DeviceHistory.RouterKey(profile) : null;

    [ObservableProperty] private ObservableCollection<NetworkClient> _clients = new();
    [ObservableProperty] private ObservableCollection<NetworkClient> _filteredClients = new();

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _selectedFilter = "Все"; // Все, В сети, 5 GHz, 2.4 GHz, LAN, Офлайн, Заблокировано

    [ObservableProperty] private int _totalCount = 0;
    [ObservableProperty] private int _onlineCount = 0;
    [ObservableProperty] private int _wifi5Count = 0;
    [ObservableProperty] private int _wifi24Count = 0;
    [ObservableProperty] private int _lanCount = 0;
    [ObservableProperty] private int _offlineCount = 0;
    [ObservableProperty] private int _blockedCount = 0;

    [ObservableProperty] private bool _isLoading = false;
    [ObservableProperty] private string _statusMessage = "Готов к сканированию";

    // Modal / Dialog for Static Lease
    [ObservableProperty] private bool _isStaticDialogOpen = false;
    [ObservableProperty] private NetworkClient? _dialogClient;
    [ObservableProperty] private string _dialogCustomName = string.Empty;
    [ObservableProperty] private string _dialogStaticIp = string.Empty;

    public ClientsViewModel(IClientManagerService clientManager, ISshService ssh)
        : this(clientManager, ssh, new DeviceHistoryStore()) { }

    internal ClientsViewModel(IClientManagerService clientManager, ISshService ssh, DeviceHistoryStore store)
    {
        _store = store;
        _clientManager = clientManager;
        _ssh = ssh;
        _ssh.ConnectionChanged += (_, _) =>
        {
            System.Threading.Interlocked.Increment(ref _generation);
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess()) dispatcher.Invoke(ResetClients);
            else ResetClients();
        };
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilter();
    partial void OnSelectedFilterChanged(string value) => ApplyFilter();

    partial void OnOnlyNewChanged(bool value) => ApplyFilter();

    private void ResetClients()
    {
        _loadedKey = null;
        _history = null;
        HistoryError = "";
        HistoryReadFailed = IsLoading = false;
        ShowHistory = OnlyNew = false;
        SearchQuery = "";
        SelectedFilter = "Все";
        CloseStaticDialog();
        Clients.Clear();
        TotalCount = OnlineCount = Wifi5Count = Wifi24Count = LanCount = OfflineCount = BlockedCount = 0;
        UpdateHistoryView();
        StatusMessage = "Готов к опросу";
    }

    [RelayCommand]
    public async Task LoadClientsAsync()
    {
        if (IsLoading) return;
        var generation = _generation;
        var key = CurrentKey;
        IsLoading = true;
        StatusMessage = "Опрос роутера и беспроводных станций...";
        try
        {
            var list = await _clientManager.GetClientsAsync();
            if (generation != _generation || key != CurrentKey) return;
            Clients = new ObservableCollection<NetworkClient>(list);
            TotalCount = Clients.Count;
            OnlineCount = Clients.Count(x => x.IsOnline);
            Wifi5Count = Clients.Count(x => x.IsOnline && x.Band == "5 GHz");
            Wifi24Count = Clients.Count(x => x.IsOnline && x.Band == "2.4 GHz");
            LanCount = Clients.Count(x => x.IsOnline && x.Band == "LAN");
            OfflineCount = Clients.Count(x => !x.IsOnline);
            BlockedCount = Clients.Count(x => x.IsBlocked);
            _loadedKey = key;
            HistoryError = "";
            HistoryReadFailed = false;
            try
            {
                _history = key == null ? null : _store.Read(key);
            }
            catch (Exception)
            {
                _history = null;
                HistoryReadFailed = true;
                HistoryError = "Не удалось открыть историю. Сохранённые данные не изменены.";
            }
            if (_history != null && OnlineCount > 0)
                SaveHistory(DeviceHistory.Observe(_history, Clients, DateTimeOffset.UtcNow));
            else UpdateHistoryView();
            StatusMessage = $"Обновлено: {DateTime.Now:HH:mm:ss} • В сети: {OnlineCount} из {TotalCount}";
        }
        catch (Exception ex)
        {
            if (generation == _generation) StatusMessage = $"Ошибка загрузки: {ex.Message}";
        }
        finally
        {
            if (generation == _generation) IsLoading = false;
        }
    }

    private void UpdateHistoryView()
    {
        OnPropertyChanged(nameof(CanStartHistory));
        HistoryEnabled = _history != null;
        if (!HistoryEnabled) ShowHistory = OnlyNew = false;
        var pending = (_history ?? []).Where(d => d.IsNew).Select(d => d.Mac).ToHashSet();
        NewCount = pending.Count;
        foreach (var client in Clients)
            client.IsNewDevice = DeviceHistory.NormalizeMac(client.MacAddress) is { } mac && pending.Contains(mac);
        ApplyFilter();
    }

    private void SaveHistory(DeviceSighting[] records)
    {
        if (_loadedKey == null || _loadedKey != CurrentKey || HistoryReadFailed) return;
        try
        {
            _store.Save(_loadedKey, records);
            _history = records;
            HistoryError = "";
        }
        catch (Exception)
        {
            HistoryError = "Не удалось сохранить историю на компьютере.";
        }
        UpdateHistoryView();
    }

    [RelayCommand]
    private void StartHistory()
    {
        if (HistoryEnabled || HistoryReadFailed || _loadedKey == null || _loadedKey != CurrentKey) return;
        var records = DeviceHistory.Observe(null, Clients, DateTimeOffset.UtcNow);
        if (records.Length == 0)
        {
            HistoryError = "Для начала обновите список, когда в сети есть устройства.";
            return;
        }
        SaveHistory(records);
        ShowHistory = HistoryEnabled;
    }

    [RelayCommand]
    private void ToggleReview(DeviceSighting? device)
    {
        if (device == null || _history == null || !_history.Contains(device)) return;
        SaveHistory(_history.Select(d => d.Mac == device.Mac ? d with { IsNew = !d.IsNew } : d).ToArray());
    }

    [RelayCommand]
    private void ClearHistory()
    {
        var key = _loadedKey;
        if (key == null || key != CurrentKey) return;
        if (MessageBox.Show("Удалить историю устройств этого профиля и отключить её запись?",
            "История устройств", MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) != MessageBoxResult.Yes || key != CurrentKey || key != _loadedKey) return;
        try
        {
            _store.Delete(key);
            _history = null;
            HistoryError = "";
            HistoryReadFailed = false;
            UpdateHistoryView();
        }
        catch (Exception)
        {
            HistoryError = "Не удалось удалить историю устройств.";
        }
    }

    private void ApplyFilter()
    {
        var q = SearchQuery?.Trim() ?? "";
        VisibleHistory = (_history ?? []).Where(d => (!OnlyNew || d.IsNew) && d.Matches(q))
            .OrderByDescending(d => d.IsNew).ThenByDescending(d => d.LastSeen).ToArray();
        var filtered = Clients.Where(c =>
        {
            // Search filter
            var matchesSearch = string.IsNullOrWhiteSpace(q) ||
                (c.DisplayName?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (c.IpAddress?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (c.MacAddress?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);

            if (!matchesSearch) return false;

            // Category filter
            return SelectedFilter switch
            {
                "В сети" => c.IsOnline,
                "5 GHz" => c.IsOnline && c.Band == "5 GHz",
                "2.4 GHz" => c.IsOnline && c.Band == "2.4 GHz",
                "LAN" => c.IsOnline && c.Band == "LAN",
                "Офлайн" => !c.IsOnline,
                "Заблокировано" => c.IsBlocked,
                _ => true
            };
        }).ToList();

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.Invoke(() =>
            {
                FilteredClients.Clear();
                foreach (var item in filtered) FilteredClients.Add(item);
            });
        }
        else
        {
            FilteredClients.Clear();
            foreach (var item in filtered) FilteredClients.Add(item);
        }
    }

    [RelayCommand]
    public void SetFilter(string filter)
    {
        SelectedFilter = filter;
    }

    [RelayCommand]
    public async Task KickClientAsync(NetworkClient? client)
    {
        if (client == null) return;
        StatusMessage = $"Сброс соединения для {client.DisplayName}...";
        var res = await _clientManager.KickClientAsync(client.MacAddress);
        StatusMessage = res.Message;
        if (res.Success)
        {
            client.IsOnline = false;
            OnlineCount = Clients.Count(x => x.IsOnline);
            OfflineCount = Clients.Count(x => !x.IsOnline);
            Wifi5Count = Clients.Count(x => x.IsOnline && x.Band == "5 GHz");
            Wifi24Count = Clients.Count(x => x.IsOnline && x.Band == "2.4 GHz");
            LanCount = Clients.Count(x => x.IsOnline && x.Band == "LAN");
            ApplyFilter();
        }
        await Task.Delay(2500);
        await LoadClientsAsync();
    }

    [RelayCommand]
    public async Task ToggleBlockInternetAsync(NetworkClient? client)
    {
        if (client == null) return;
        var nextBlock = !client.IsBlocked;
        StatusMessage = nextBlock ? $"Блокировка интернета для {client.DisplayName}..." : $"Разблокировка {client.DisplayName}...";
        
        var res = await _clientManager.BlockClientInternetAsync(client.MacAddress, nextBlock);
        StatusMessage = res.Message;
        if (res.Success)
        {
            client.IsBlocked = nextBlock;
            BlockedCount = Clients.Count(x => x.IsBlocked);
            ApplyFilter();
        }
    }

    [RelayCommand]
    public void OpenStaticDialog(NetworkClient? client)
    {
        if (client == null) return;
        DialogClient = client;
        DialogCustomName = !string.IsNullOrWhiteSpace(client.CustomName) ? client.CustomName : (client.Hostname != "*" ? client.Hostname : "");
        DialogStaticIp = client.IpAddress != "N/A" ? client.IpAddress : "192.168.10.";
        IsStaticDialogOpen = true;
    }

    [RelayCommand]
    public void CloseStaticDialog()
    {
        IsStaticDialogOpen = false;
        DialogClient = null;
    }

    [RelayCommand]
    public async Task SaveStaticLeaseAsync()
    {
        if (DialogClient == null) return;
        StatusMessage = $"Фиксация статического IP {DialogStaticIp}...";
        var res = await _clientManager.SetStaticLeaseAsync(DialogClient.MacAddress, DialogStaticIp, DialogCustomName);
        StatusMessage = res.Message;
        IsStaticDialogOpen = false;
        await LoadClientsAsync();
    }

    [RelayCommand]
    public async Task DeleteStaticLeaseAsync(NetworkClient? client)
    {
        if (client == null) return;
        StatusMessage = $"Удаление фиксации статического IP для {client.DisplayName}...";
        var res = await _clientManager.DeleteStaticLeaseAsync(client.MacAddress);
        StatusMessage = res.Message;
        await LoadClientsAsync();
    }

    [RelayCommand]
    public void CopyIp(string? ip)
    {
        if (!string.IsNullOrWhiteSpace(ip) && ip != "N/A")
        {
            Clipboard.SetText(ip);
            StatusMessage = $"IP-адрес {ip} скопирован в буфер обмена";
        }
    }

    [RelayCommand]
    public void CopyMac(string? mac)
    {
        if (!string.IsNullOrWhiteSpace(mac))
        {
            Clipboard.SetText(mac);
            StatusMessage = $"MAC-адрес {mac} скопирован в буфер обмена";
        }
    }
}
