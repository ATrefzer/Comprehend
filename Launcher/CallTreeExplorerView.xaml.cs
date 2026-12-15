using System;
using System.Threading.Tasks;
using System.Windows;
using Launcher.Models;
using Launcher.Profiler;

namespace Launcher
{
    /// <summary>
    ///     Thin host window around the reusable SequenceTraceExplorerControl.
    /// </summary>
    public partial class CallTreeExplorerView : Window
    {
        public CallTreeExplorerView()
        {
            InitializeComponent();
            ExplorerControl.ExportRequested += (root, simplify) => ExportAction?.Invoke(root, simplify);
        }

        public Action<TreeCall, bool> ExportAction { get; set; }

        public Task LoadProfileAsync(string profilePath, string indexPath, Filter filter)
        {
            return ExplorerControl.LoadProfileAsync(profilePath, indexPath, filter);
        }
    }
}
