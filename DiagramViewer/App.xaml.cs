using System;
using System.IO;
using System.Text;
using System.Windows;

namespace DiagramViewer
{
    public sealed class ViewerLaunchRequest
    {
        public string Title { get; init; } = "Diagram Viewer";
        public string SvgContent { get; init; } = string.Empty;
        public string SourceFilePath { get; init; }
    }

    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            var request = ParseArguments(e.Args);
            var window = new MainWindow(request);
            window.Show();
        }

        private static ViewerLaunchRequest ParseArguments(string[] args)
        {
            string filePath = null;
            string title = null;
            bool forceStdin = false;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg == "--stdin" || arg == "-")
                {
                    forceStdin = true;
                }
                else if ((arg == "--title" || arg == "-t") && i + 1 < args.Length)
                {
                    title = args[++i];
                }
                else if (!arg.StartsWith("--") && filePath == null)
                {
                    filePath = arg;
                }
            }

            if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
            {
                string content = File.ReadAllText(filePath, Encoding.UTF8);
                return new ViewerLaunchRequest
                {
                    Title = title ?? $"Diagram Viewer - {Path.GetFileName(filePath)}",
                    SvgContent = content,
                    SourceFilePath = filePath
                };
            }

            if (forceStdin || Console.IsInputRedirected)
            {
                using var reader = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
                string content = reader.ReadToEnd();
                return new ViewerLaunchRequest
                {
                    Title = title ?? "Diagram Viewer",
                    SvgContent = content
                };
            }

            return new ViewerLaunchRequest
            {
                Title = title ?? "Diagram Viewer",
                SvgContent =
                    "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"540\" height=\"110\" viewBox=\"0 0 540 110\">" +
                    "<rect width=\"540\" height=\"110\" fill=\"#ffffff\"/>" +
                    "<text x=\"270\" y=\"60\" text-anchor=\"middle\" font-family=\"Segoe UI, Arial, sans-serif\" font-size=\"14\" fill=\"#333333\">" +
                    "Open an .svg file or pipe SVG via --stdin</text></svg>"
            };
        }
    }
}
