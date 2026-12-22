using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;

namespace Rewind.Pc;

public partial class LanRoomWindow : Window
{
    internal LanRoom? Room { get; private set; }

    public LanRoomWindow()
    {
        InitializeComponent();
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
            .Select(item => item.Address)
            .Where(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
            .Distinct()
            .Append(IPAddress.Loopback);
        localAddress.ItemsSource = addresses.ToArray();
        localAddress.SelectedIndex = 0;
        createRoom.Checked += ChangeMode;
        joinRoom.Checked += ChangeMode;
        ChangeMode();
    }

    private void ChangeMode(object? sender = null, RoutedEventArgs? args = null)
    {
        var host = createRoom.IsChecked == true;
        hostFields.Visibility = host ? Visibility.Visible : Visibility.Collapsed;
        joinFields.Visibility = host ? Visibility.Collapsed : Visibility.Visible;
        errorText.Text = "";
    }

    private void Confirm(object sender, RoutedEventArgs args)
    {
        if (!int.TryParse(portText.Text, out var port) || port is < 1 or > 65535)
        {
            errorText.Text = "请输入 1 到 65535 之间的端口。";
            return;
        }

        var host = createRoom.IsChecked == true;
        var address = localAddress.SelectedItem as IPAddress;
        if (!host && (!IPAddress.TryParse(remoteAddress.Text.Trim(), out address) ||
            address.AddressFamily != AddressFamily.InterNetwork))
        {
            errorText.Text = "请输入房主显示的 IPv4 地址，例如 192.168.1.20。";
            return;
        }
        if (address is null)
            return;

        Room = new LanRoom(host, address, port);
        DialogResult = true;
    }
}
