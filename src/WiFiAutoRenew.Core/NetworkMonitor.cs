using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace WiFiAutoRenew.Core;

/// <param name="Connected">有符合條件（預設為 Wi-Fi）的介面已連線。</param>
/// <param name="HasGateway">該介面有 Default Gateway。</param>
/// <param name="WindowsReportsInternet">Windows Network List Manager 認為 Internet 可用。</param>
public sealed record NetworkSnapshot(bool Connected, bool HasGateway, bool WindowsReportsInternet);

public interface INetworkMonitor : IDisposable
{
    /// <summary>網路位址或可用性改變；可能短時間內連續觸發。</summary>
    event Action? Changed;

    NetworkSnapshot GetSnapshot(bool requireWifi);
}

/// <summary>被動讀取 Windows 的網路狀態，不發送任何封包。</summary>
public sealed class NetworkMonitor : INetworkMonitor
{
    private readonly IAppLog _log;
    private bool _nlmFailureLogged;

    public NetworkMonitor(IAppLog log)
    {
        _log = log;
        NetworkChange.NetworkAddressChanged += OnAddressChanged;
        NetworkChange.NetworkAvailabilityChanged += OnAvailabilityChanged;
    }

    public event Action? Changed;

    public NetworkSnapshot GetSnapshot(bool requireWifi)
    {
        var connected = false;
        var hasGateway = false;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || !IsRelevant(nic.NetworkInterfaceType, requireWifi))
            {
                continue;
            }

            connected = true;
            hasGateway |= HasDefaultGateway(nic);
        }

        return new NetworkSnapshot(connected, hasGateway, WindowsReportsInternet());
    }

    public static bool IsRelevant(NetworkInterfaceType type, bool requireWifi) =>
        requireWifi
            ? type == NetworkInterfaceType.Wireless80211
            : type is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel);

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnAddressChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnAvailabilityChanged;
    }

    private void OnAddressChanged(object? sender, EventArgs e) => Changed?.Invoke();

    private void OnAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => Changed?.Invoke();

    private static bool HasDefaultGateway(NetworkInterface nic)
    {
        try
        {
            return nic.GetIPProperties().GatewayAddresses.Any(g =>
                g.Address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6
                && !g.Address.Equals(System.Net.IPAddress.Any)
                && !g.Address.Equals(System.Net.IPAddress.IPv6Any));
        }
        catch (NetworkInformationException)
        {
            return false; // 介面在列舉途中消失。
        }
    }

    private bool WindowsReportsInternet()
    {
        try
        {
            var manager = (INetworkListManager)new NetworkListManagerClass();
            try
            {
                return manager.IsConnectedToInternet;
            }
            finally
            {
                Marshal.ReleaseComObject(manager);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            if (!_nlmFailureLogged)
            {
                _nlmFailureLogged = true;
                _log.Warn($"Network List Manager Unavailable ({ex.GetType().Name})");
            }

            return false; // 退回以 HTTP 探測判斷。
        }
    }

    [ComImport, Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B")]
    private class NetworkListManagerClass;

    // 方法順序必須與 netlistmgr.h 的 vtable 一致；前四個用不到，僅佔位。
    [ComImport, Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkListManager
    {
        void GetNetworks();
        void GetNetwork();
        void GetNetworkConnections();
        void GetNetworkConnection();
        bool IsConnectedToInternet { [return: MarshalAs(UnmanagedType.VariantBool)] get; }
    }
}
