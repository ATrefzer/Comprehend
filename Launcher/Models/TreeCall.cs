using System.Collections.Generic;
using System.Diagnostics;
using Launcher.Profiler;

namespace Launcher.Models
{
    /// <summary>
    ///     Adds further information to FunctionInfo derived from the stack trace like the called children.
    ///     For a call tree each time a function is called it gets a new FunctionCall instance.
    ///     This class also stores user information like the IsIncluded flag.
    /// </summary>
    [DebuggerDisplay("Func: {FullName} Banned={IsBanned}")]
    public class TreeCall : FunctionCall
    {
        private List<TreeCall> _children;

        public TreeCall(FunctionInfo info) : base(info)
        {
            // By default the pre-filtered functions are not included.
            IsIncluded = !info.IsBanned;
        }

        public bool HasChildren => _children != null && _children.Count > 0;

        public List<TreeCall> Children => _children ??= new List<TreeCall>();

        public void AddChild(TreeCall child)
        {
            (_children ??= new List<TreeCall>()).Add(child);
        }

        /// <summary>
        ///     Custom filtering.
        ///     For sequence diagrams. Allow including banned functions!
        /// </summary>
        public bool IsIncluded { get; set; }

        public static TreeCall CreateActor()
        {
            return new Actor();
        }

        public TreeCall Clone(bool removeBannedBranches)
        {
            var clone = new TreeCall(Info);
            Clone(this, clone);
            if (removeBannedBranches)
            {
                RemoveBannedBranches(clone);
            }

            return clone;
        }

        private static void Clone(TreeCall original, TreeCall clone)
        {
            if (!original.HasChildren)
            {
                return;
            }

            clone._children = new List<TreeCall>(original._children.Count);
            foreach (var child in original._children)
            {
                var newChild = new TreeCall(child.Info);
                clone._children.Add(newChild);
                Clone(child, newChild);
            }
        }

        private static void RemoveBannedBranches(TreeCall root)
        {
            if (!root.HasChildren)
            {
                return;
            }

            foreach (var child in root._children)
            {
                RemoveBannedBranches(child);
            }

            // Remove all banned children without further children
            // If root is banned itself and all children are removed we get rid of it in the next level.
            root._children.RemoveAll(call => call.IsBanned && !call.HasChildren);
        }

        private class Actor : TreeCall
        {
            public Actor() : base(new FunctionInfo(0, "Actor.Caller", true, false))
            {
                IsIncluded = true;
            }
        }
    }
}
