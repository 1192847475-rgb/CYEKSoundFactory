namespace CYEKSoundFactory;
public partial class App : System.Windows.Application
{
    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        base.OnStartup(e);
        if (MainWindow == null) new MainWindow { WindowState = System.Windows.WindowState.Maximized }.Show();
    }
}
