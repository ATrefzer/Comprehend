using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Launcher.Models;

namespace Launcher
{
    /// <summary>
    ///     Virtualized flat-list tree explorer supporting multi-select and instant search.
    /// </summary>
    public partial class CallTreeExplorerView
    {
        public CallTreeExplorerView()
        {
            InitializeComponent();
        }

        public Action<TreeCall, bool> ExportAction { get; set; }

        private CallTreeExplorerViewModel ViewModel => DataContext as CallTreeExplorerViewModel;

        private List<FlatTreeNode> GetSelectedNodes()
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

        private FlatTreeNode GetPrimarySelectedNode()
        {
            return TreeListView.SelectedItem as FlatTreeNode;
        }

        private void Expander_OnClick(object sender, RoutedEventArgs e)
        {
            if (sender is ToggleButton btn && btn.DataContext is FlatTreeNode node)
            {
                ViewModel?.ToggleExpand(node);
                e.Handled = true;
            }
        }

        private void TreeListView_OnMouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // Ignore double-clicks originating on the checkbox or expander button
            var source = e.OriginalSource as DependencyObject;
            while (source != null && source != TreeListView)
            {
                if (source is CheckBox || source is ToggleButton)
                {
                    return;
                }
                source = VisualTreeHelper.GetParent(source);
            }

            var node = GetPrimarySelectedNode();
            if (node != null && node.HasChildren)
            {
                ViewModel?.ToggleExpand(node);
                e.Handled = true;
            }
        }

        private void TreeListView_OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            var vm = ViewModel;
            if (vm == null)
            {
                return;
            }

            if (e.Key == Key.Space)
            {
                var selected = GetSelectedNodes();
                if (selected.Count > 0)
                {
                    vm.ToggleIncludedForNodes(selected);
                    e.Handled = true;
                }
                return;
            }

            var current = GetPrimarySelectedNode();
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
                        vm.SetExpanded(current, true);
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
                    vm.SetExpanded(current, false);
                    e.Handled = true;
                }
                else
                {
                    var parent = vm.GetParentNode(current);
                    if (parent != null)
                    {
                        int parentVisibleIdx = vm.VisibleItems.IndexOf(parent);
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

        private void Search_OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ViewModel?.SearchCommand.Execute(Search.Text);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                Search.Text = string.Empty;
                ViewModel?.SearchCommand.Execute(string.Empty);
                e.Handled = true;
            }
        }

        private void ClearSearch_OnClick(object sender, RoutedEventArgs e)
        {
            Search.Text = string.Empty;
            ViewModel?.SearchCommand.Execute(string.Empty);
            Search.Focus();
        }

        private void MenuItem_OnExport(object sender, RoutedEventArgs e)
        {
            var node = GetPrimarySelectedNode();
            if (node != null)
            {
                ExportAction?.Invoke(node.Call, false);
            }
        }

        private void MenuItem_OnExportSimplified(object sender, RoutedEventArgs e)
        {
            var node = GetPrimarySelectedNode();
            if (node != null)
            {
                ExportAction?.Invoke(node.Call, true);
            }
        }

        private void MenuItem_OnIncludeSelected(object sender, RoutedEventArgs e)
        {
            ViewModel?.SetIncludedForNodes(GetSelectedNodes(), true);
        }

        private void MenuItem_OnExcludeSelected(object sender, RoutedEventArgs e)
        {
            ViewModel?.SetIncludedForNodes(GetSelectedNodes(), false);
        }

        private void MenuItem_OnSelectBranch(object sender, RoutedEventArgs e)
        {
            ViewModel?.SetIncludedForBranches(GetSelectedNodes(), true);
        }

        private void MenuItem_OnDeselectBranch(object sender, RoutedEventArgs e)
        {
            ViewModel?.SetIncludedForBranches(GetSelectedNodes(), false);
        }

        private void MenuItem_OnUnfold(object sender, RoutedEventArgs e)
        {
            ViewModel?.SetExpandedForBranches(GetSelectedNodes(), true);
        }

        private void MenuItem_OnCollapse(object sender, RoutedEventArgs e)
        {
            ViewModel?.SetExpandedForBranches(GetSelectedNodes(), false);
        }

        private void MenuItem_OnRemoveAllBannedBranches(object sender, RoutedEventArgs e)
        {
            ViewModel?.RemoveBannedBranches();
        }
    }
}
