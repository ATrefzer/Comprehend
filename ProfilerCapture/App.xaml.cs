using System;
using System.Windows;

namespace ProfilerCapture
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            string initialTarget = null;
            string initialOutput = null;

            for (int i = 0; i < e.Args.Length; i++)
            {
                if ((e.Args[i] == "--target" || e.Args[i] == "-t") && i + 1 < e.Args.Length)
                {
                    initialTarget = e.Args[++i];
                }
                else if ((e.Args[i] == "--output" || e.Args[i] == "-o") && i + 1 < e.Args.Length)
                {
                    initialOutput = e.Args[++i];
                }
            }

            var vm = new CaptureViewModel(initialTarget, initialOutput);
            var wnd = new MainWindow { DataContext = vm };
            wnd.Closed += (_, _) => vm.Dispose();
            wnd.Show();
        }
    }
}
