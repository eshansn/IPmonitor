using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;

namespace IPPingMonitor.Desktop;

public enum DialogTone { Info, Warning, Error }

public partial class AppDialog : Window
{
    private AppDialog(Window owner, string heading, string message, DialogTone tone, bool confirmation)
    {
        InitializeComponent();
        WindowFrameTheme.Apply(this);
        Owner = owner;
        Title = heading;
        Heading.Text = heading;
        Message.Text = message;
        DialogGlyph.Stroke = (Brush)FindResource(tone switch
        {
            DialogTone.Warning => "WarningBrush",
            DialogTone.Error => "OfflineBrush",
            _ => "PrimaryBrush"
        });
        CancelButton.Visibility = confirmation ? Visibility.Visible : Visibility.Collapsed;
        AcceptButton.Content = confirmation ? "Remove" : "OK";
    }

    public static void Show(Window owner, string heading, string message, DialogTone tone = DialogTone.Info)
        => new AppDialog(owner, heading, message, tone, false).ShowDialog();

    public static bool ConfirmRemoval(Window owner, string heading, string message)
        => new AppDialog(owner, heading, message, DialogTone.Warning, true).ShowDialog() == true;

    private void Accept_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
