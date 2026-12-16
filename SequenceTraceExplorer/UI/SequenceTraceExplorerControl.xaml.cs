using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SequenceTraceExplorer.Models;
using SequenceTraceExplorer.Profiler;

namespace SequenceTraceExplorer.UI
{
    public partial class SequenceTraceExplorerControl : UserControl
    {
        public SequenceTraceExplorerControl()
        {
            InitializeComponent();
            DataContext = new SequenceTraceExplorerViewModel();
        }

        public SequenceTraceExplorerViewModel ViewModel => DataContext as SequenceTraceExplorerViewModel;

        public event Action<TreeCall, bool> ExportRequested;

        public Task LoadProfileAsync(string profilePath, string indexPath, Filter filter = null)
        {
            return ViewModel.LoadProfileAsync(profilePath, indexPath, filter);
        }

        public void LoadPreloadedProfile(string profilePath, Dictionary<ulong, FunctionInfo> idToFuncInfo, ProfileSummary summary)
        {
            ViewModel.LoadPreloadedProfile(profilePath, idToFuncInfo, summary);
        }

        public Task SelectEntryFunctionAsync(string fullName)
        {
            return ViewModel.SelectEntryFunctionAsync(fullName);
        }

        private List<FlatTreeNode> GetSelectedTreeNodes()
        {
            var result = new List<FlatTreeNode>(TreeListView.SelectedItems.Count);
            foreach (var item in TreeListView.SelectedItems)
            {
                if (item is FlatTreeNode node)
                {
                    result.Add(node);
                }
            }
            return result;
        }

        private FlatTreeNode GetPrimarySelectedTreeNode() => TreeListView.SelectedItem as FlatTreeNode;

        private void ClearFunctionFilter_OnClick(object sender, RoutedEventArgs e)
        {
            if (ViewModel != null)
            {
                ViewModel.FunctionSearchText = string.Empty;
            }
            FunctionSearchBox.Focus();
        }

        private void ClearTreeSearch_OnClick(object sender, RoutedEventArgs e)
        {
            TreeSearchBox.Text = string.Empty;
            ViewModel?.CallTreeVm.SearchCommand.Execute(string.Empty);
            TreeSearchBox.Focus();
        }

        private void TreeSearch_OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ViewModel?.CallTreeVm.SearchCommand.Execute(TreeSearchBox.Text);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                TreeSearchBox.Text = string.Empty;
                ViewModel?.CallTreeVm.SearchCommand.Execute(string.Empty);
                e.Handled = true;
            }
        }

        private void BackButton_OnClick(object sender, RoutedEventArgs e) => ViewModel?.CallTreeVm.NavigateBack();

        private void DepthButton_OnClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out int depth))
            {
                ViewModel?.CallTreeVm.SetIncludedByMaxDepth(depth, adjustExpansion: depth <= 4);
            }
        }

        private void ToolbarExport_OnClick(object sender, RoutedEventArgs e)
        {
            var root = ViewModel?.CallTreeVm.CurrentRoot;
            if (root != null)
            {
                ExportRequested?.Invoke(root, false);
            }
        }

        private void ToolbarExportSimplified_OnClick(object sender, RoutedEventArgs e)
        {
            var root = ViewModel?.CallTreeVm.CurrentRoot;
            if (root != null)
            {
                ExportRequested?.Invoke(root, true);
            }
        }

        private async void ToolbarCopyMermaid_OnClick(object sender, RoutedEventArgs e)
        {
            var root = ViewModel?.CallTreeVm.CurrentRoot;
            if (root == null)
            {
                return;
            }

            bool simplify = (Keyboard.Modifiers & ModifierKeys.Shift) == 0;
            await CopyMermaidToClipboardAsync(root, simplify);
        }

        private async Task CopyMermaidToClipboardAsync(TreeCall root, bool simplify)
        {
            string mermaid = SequenceDiagramExport.BuildMermaid(root, title: null, simplify: simplify);
            Clipboard.SetText(mermaid);

            if (CopyMermaidButton != null)
            {
                CopyMermaidButton.Content = "Copied!";
                await Task.Delay(1500);
                CopyMermaidButton.Content = "Copy Mermaid";
            }
        }

        private void Expander_OnClick(object sender, RoutedEventArgs e)
        {
            if (sender is ToggleButton btn && btn.DataContext is FlatTreeNode node)
            {
                ViewModel?.CallTreeVm.ToggleExpand(node);
                e.Handled = true;
            }
        }

        private void TreeListView_OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var source = e.OriginalSource as DependencyObject;
            while (source != null && source != TreeListView)
            {
                if (source is CheckBox || source is ToggleButton)
                {
                    return;
                }
                source = VisualTreeHelper.GetParent(source);
            }

            var node = GetPrimarySelectedTreeNode();
            if (node != null && node.HasChildren)
            {
                ViewModel?.CallTreeVm.ToggleExpand(node);
                e.Handled = true;
            }
        }

        private void TreeListView_OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            var treeVm = ViewModel?.CallTreeVm;
            if (treeVm == null)
            {
                return;
            }

            if (e.Key == Key.Left && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)
            {
                if (treeVm.CanNavigateBack)
                {
                    treeVm.NavigateBack();
                    e.Handled = true;
                }
                return;
            }

            if (e.Key == Key.Space)
            {
                var selected = GetSelectedTreeNodes();
                if (selected.Count > 0)
                {
                    treeVm.ToggleIncludedForNodes(selected);
                    e.Handled = true;
                }
                return;
            }

            var current = GetPrimarySelectedTreeNode();
            if (current == null)
            {
                return;
            }

            if (e.Key == Key.Right)
            {
                if (current.HasChildren)
                {
                    if (!current.IsExpanded)
                    {
                        treeVm.SetExpanded(current, true);
                    }
                    else
                    {
                        int nextIdx = TreeListView.SelectedIndex + 1;
                        if (nextIdx < TreeListView.Items.Count)
                        {
                            SelectSingleIndex(nextIdx);
                        }
                    }
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Left)
            {
                if (current.HasChildren && current.IsExpanded)
                {
                    treeVm.SetExpanded(current, false);
                    e.Handled = true;
                }
                else
                {
                    var parent = treeVm.GetParentNode(current);
                    if (parent != null)
                    {
                        int parentVisibleIdx = treeVm.VisibleItems.IndexOf(parent);
                        if (parentVisibleIdx >= 0)
                        {
                            SelectSingleIndex(parentVisibleIdx);
                            e.Handled = true;
                        }
                    }
                }
            }
        }

        private void SelectSingleIndex(int index)
        {
            TreeListView.SelectedItems.Clear();
            TreeListView.SelectedIndex = index;
            TreeListView.ScrollIntoView(TreeListView.Items[index]);
            if (TreeListView.ItemContainerGenerator.ContainerFromIndex(index) is ListViewItem item)
            {
                item.Focus();
            }
        }

        private void MenuItem_OnZoomIn(object sender, RoutedEventArgs e)
        {
            var node = GetPrimarySelectedTreeNode();
            if (node != null)
            {
                ViewModel?.CallTreeVm.ZoomInto(node);
            }
        }

        private void MenuItem_OnExport(object sender, RoutedEventArgs e)
        {
            var node = GetPrimarySelectedTreeNode();
            if (node != null)
            {
                ExportRequested?.Invoke(node.Call, false);
            }
        }

        private void MenuItem_OnExportSimplified(object sender, RoutedEventArgs e)
        {
            var node = GetPrimarySelectedTreeNode();
            if (node != null)
            {
                ExportRequested?.Invoke(node.Call, true);
            }
        }

        private async void MenuItem_OnCopyMermaid(object sender, RoutedEventArgs e)
        {
            var node = GetPrimarySelectedTreeNode();
            if (node != null)
            {
                bool simplify = (Keyboard.Modifiers & ModifierKeys.Shift) == 0;
                await CopyMermaidToClipboardAsync(node.Call, simplify);
            }
        }

        private void MenuItem_OnIncludeSelected(object sender, RoutedEventArgs e) => ViewModel?.CallTreeVm.SetIncludedForNodes(GetSelectedTreeNodes(), true);
        private void MenuItem_OnExcludeSelected(object sender, RoutedEventArgs e) => ViewModel?.CallTreeVm.SetIncludedForNodes(GetSelectedTreeNodes(), false);
        private void MenuItem_OnSelectBranch(object sender, RoutedEventArgs e) => ViewModel?.CallTreeVm.SetIncludedForBranches(GetSelectedTreeNodes(), true);
        private void MenuItem_OnDeselectBranch(object sender, RoutedEventArgs e) => ViewModel?.CallTreeVm.SetIncludedForBranches(GetSelectedTreeNodes(), false);
        private void MenuItem_OnUnfold(object sender, RoutedEventArgs e) => ViewModel?.CallTreeVm.SetExpandedForBranches(GetSelectedTreeNodes(), true);
        private void MenuItem_OnCollapse(object sender, RoutedEventArgs e) => ViewModel?.CallTreeVm.SetExpandedForBranches(GetSelectedTreeNodes(), false);
        private void MenuItem_OnRemoveAllBannedBranches(object sender, RoutedEventArgs e) => ViewModel?.CallTreeVm.RemoveBannedBranches();
    }
}
