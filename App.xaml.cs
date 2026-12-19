namespace CYEKSoundFactory;
public partial class App : System.Windows.Application
{
    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        if (e.Args.Length == 4 && e.Args[0] == "--apply") { Updates.Apply(e.Args); Shutdown(); return; }
        base.OnStartup(e);
        if (MainWindow == null) new MainWindow { WindowState = System.Windows.WindowState.Maximized }.Show();
    }
}
