using System.Diagnostics;
using System.Windows;
using System.Windows.Navigation;

namespace Rootlet.App;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = $"Version {typeof(AboutWindow).Assembly.GetName().Version?.ToString(3)}";
    }

    void Link_Click(object sender, RequestNavigateEventArgs e)
    {
        Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        e.Handled = true;
    }
}
