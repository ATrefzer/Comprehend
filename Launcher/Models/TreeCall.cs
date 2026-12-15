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
            var rootClone = new TreeCall(Info) { IsIncluded = IsIncluded };

            // Iterative clone (immune to StackOverflowException on deeply recursive traces)
            var stack = new Stack<(TreeCall Original, TreeCall Clone)>();
            stack.Push((this, rootClone));

            while (stack.Count > 0)
            {
                var (original, clone) = stack.Pop();
                if (!original.HasChildren)
                {
                    continue;
                }

                var origChildren = original._children;
                var clonedChildren = new List<TreeCall>(origChildren.Count);
                clone._children = clonedChildren;

                for (int i = 0; i < origChildren.Count; i++)
                {
                    var child = origChildren[i];
                    var childClone = new TreeCall(child.Info) { IsIncluded = child.IsIncluded };
                    clonedChildren.Add(childClone);
                    if (child.HasChildren)
                    {
                        stack.Push((child, childClone));
                    }
                }
            }

            if (removeBannedBranches)
            {
                RemoveBannedBranches(rootClone);
            }

            return rootClone;
        }

        private static void RemoveBannedBranches(TreeCall root)
        {
            // Iterative post-order traversal
            var visitStack = new Stack<TreeCall>();
            var postOrder = new Stack<TreeCall>();
            visitStack.Push(root);

            while (visitStack.Count > 0)
            {
                var current = visitStack.Pop();
                if (!current.HasChildren)
                {
                    continue;
                }

                postOrder.Push(current);
                var children = current._children;
                for (int i = 0; i < children.Count; i++)
                {
                    if (children[i].HasChildren)
                    {
                        visitStack.Push(children[i]);
                    }
                }
            }

            while (postOrder.Count > 0)
            {
                var node = postOrder.Pop();
                node._children.RemoveAll(call => call.IsBanned && !call.HasChildren);
            }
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
