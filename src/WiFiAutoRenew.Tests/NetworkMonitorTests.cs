using System.Net.NetworkInformation;
using WiFiAutoRenew.Core;

namespace WiFiAutoRenew.Tests;

public class NetworkMonitorTests
{
    [Fact]
    public void Reads_real_windows_state_without_network_list_manager_errors()
    {
        var log = new MemoryLog();
        using var monitor = new NetworkMonitor(log);
        var wired = monitor.GetSnapshot(requireWifi: false);
        Assert.Empty(log.Lines);
        Assert.Equal(NetworkInterface.GetIsNetworkAvailable(), wired.Connected);
    }

    [Fact]
    public void Wifi_requirement_matches_the_adapters_that_are_up()
    {
        using var monitor = new NetworkMonitor(new MemoryLog());
        var hasWifi = NetworkInterface.GetAllNetworkInterfaces().Any(n =>
            n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
        Assert.Equal(hasWifi, monitor.GetSnapshot(requireWifi: true).Connected);
    }

    [Theory]
    [InlineData(NetworkInterfaceType.Wireless80211, true, true)]
    [InlineData(NetworkInterfaceType.Ethernet, true, false)]
    [InlineData(NetworkInterfaceType.Ethernet, false, true)]
    [InlineData(NetworkInterfaceType.Loopback, false, false)]
    [InlineData(NetworkInterfaceType.Tunnel, false, false)]
    public void Filters_interfaces_by_type(NetworkInterfaceType type, bool requireWifi, bool expected) =>
        Assert.Equal(expected, NetworkMonitor.IsRelevant(type, requireWifi));
}
