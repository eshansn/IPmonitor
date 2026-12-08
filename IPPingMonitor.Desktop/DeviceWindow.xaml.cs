using System.Net;
using System.Windows;
using IPPingMonitor.Core;

namespace IPPingMonitor.Desktop;

public partial class DeviceWindow : Window
{
    private readonly Guid _id;
    public DeviceConfig? Result { get; private set; }

    public DeviceWindow(DeviceConfig? existing)
    {
        InitializeComponent();
        WindowFrameTheme.Apply(this);
        Title = existing is null ? "Add IP" : "Edit IP";
        HeadingText.Text = existing is null ? "Add IP address" : "Edit IP address";
        _id = existing?.Id ?? Guid.NewGuid();
        NameInput.Text = existing?.Name ?? "";
        AddressInput.Text = existing?.Address ?? "";
        EnabledInput.IsChecked = existing?.IsEnabled ?? true;
        Loaded += (_, _) => NameInput.Focus();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var name = NameInput.Text.Trim();
        var address = AddressInput.Text.Trim();
        if (name.Length == 0 || !IPAddress.TryParse(address, out var ip))
        {
            AppDialog.Show(this, "Invalid device", "Enter a name and a valid IPv4 or IPv6 address.", DialogTone.Warning);
            return;
        }
        Result = new DeviceConfig { Id = _id, Name = name, Address = ip.ToString(), IsEnabled = EnabledInput.IsChecked == true };
        DialogResult = true;
    }
}
