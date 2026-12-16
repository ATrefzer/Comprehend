using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using SequenceTraceExplorer.Models;

namespace SequenceTraceExplorer.UI
{
    public sealed class FlatTreeNode : INotifyPropertyChanged
    {
        private readonly Action _onIncludedChanged;
        private bool _isExpanded;
        private bool _isHighlighted;

        public FlatTreeNode(TreeCall call, int index, int parentIndex, int depth, Action onIncludedChanged = null)
        {
            Call = call;
            Index = index;
            ParentIndex = parentIndex;
            Depth = depth;
            Indent = new Thickness(depth * 16, 0, 0, 0);
            _onIncludedChanged = onIncludedChanged;
        }

        public TreeCall Call { get; }
        public int Index { get; }
        public int ParentIndex { get; }
        public int SubtreeEnd { get; internal set; }
        public int Depth { get; }
        public Thickness Indent { get; }
        public bool HasChildren => Call.HasChildren;
        public string Name => Call.FullName;
        public bool IsBanned => Call.IsBanned;
        public bool IsRecursive => Call.IsRecursive;

        public bool IsIncluded
        {
            get => Call.IsIncluded;
            set
            {
                if (Call.IsIncluded != value)
                {
                    Call.IsIncluded = value;
                    OnPropertyChanged();
                    _onIncludedChanged?.Invoke();
                }
            }
        }

        public bool IsExpanded
        {
            get => _isExpanded;
            set
            {
                if (_isExpanded != value)
                {
                    _isExpanded = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsHighlighted
        {
            get => _isHighlighted;
            set
            {
                if (_isHighlighted != value)
                {
                    _isHighlighted = value;
                    OnPropertyChanged();
                }
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
