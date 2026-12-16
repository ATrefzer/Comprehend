using System.IO;
using System.Windows;

namespace Launcher
{
    public partial class App : Application
    {
        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            var mainWindow = new MainWindow();
            Current.MainWindow = mainWindow;
            mainWindow.Show();

            if (e.Args.Length > 0 && File.Exists(e.Args[0]))
            {
                await mainWindow.LoadProfileFileAsync(e.Args[0]);
            }
        }
    }
}
