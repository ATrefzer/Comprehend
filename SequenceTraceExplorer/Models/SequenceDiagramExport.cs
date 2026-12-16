using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using SequenceTraceExplorer.Diagrams;

namespace SequenceTraceExplorer.Models
{
    /// <summary>
    ///     Exports a curated TreeCall into an SVG sequence diagram (or any custom ISequenceDiagramBuilder).
    /// </summary>
    public sealed class SequenceDiagramExport
    {
        private readonly ISequenceDiagramBuilder _builder;
        private Stack<TreeCall> _visibleParents;

        public SequenceDiagramExport(string title, bool simplify)
            : this(new SvgSequenceBuilder(title, simplify))
        {
        }

        public SequenceDiagramExport(ISequenceDiagramBuilder builder)
        {
            _builder = builder ?? throw new ArgumentNullException(nameof(builder));
        }

        public static string BuildMermaid(TreeCall funcCall, string title = null, bool simplify = true)
        {
            var exporter = new SequenceDiagramExport(new MermaidSequenceBuilder(title, simplify));
            return exporter.BuildText(funcCall);
        }

        public string BuildText(TreeCall funcCall)
        {
            Export(funcCall);
            return _builder.Build();
        }

        public void Export(string outputPath, TreeCall funcCall)
        {
            var text = BuildText(funcCall);
            File.WriteAllText(outputPath, text);
        }

        private void Export(TreeCall funcCall)
        {
            _visibleParents = new Stack<TreeCall>();
            _builder.AddCategory("indirect", "color", "#0000FF");

            if (funcCall == null)
            {
                throw new InvalidOperationException("No sequence to generate.");
            }

            var actor = TreeCall.CreateActor();
            Call(actor, funcCall);
        }

        private void Call(TreeCall source, TreeCall target)
        {
            if (source.IsIncluded && target.IsIncluded)
            {
                InvokeFunction(source, target);
            }
            else if (!source.IsIncluded && target.IsIncluded)
            {
                var parent = _visibleParents.Count > 0 ? _visibleParents.Peek() : TreeCall.CreateActor();
                InvokeFunction(parent, target, "indirect");
            }

            if (target.HasChildren)
            {
                foreach (var child in target.Children)
                {
                    Call(target, child);
                }
            }

            EndFunction(target);
        }

        private void InvokeFunction(IFunctionPresentation source, TreeCall target, string category = null)
        {
            if (target.IsCtor && source.TypeName != target.TypeName)
            {
                _builder.NewObject(target);
            }

            if (category == null)
            {
                _builder.AddEdge(source, target);
            }
            else
            {
                _builder.AddEdge(source, target, category);
            }

            _visibleParents.Push(target);

            if (!target.IsCtor)
            {
                _builder.Activate(target);
            }
        }

        private void EndFunction(TreeCall target)
        {
            if (target.IsIncluded)
            {
                if (!target.IsCtor)
                {
                    _builder.Deactivate(target);
                }

                if (_visibleParents.Count > 0)
                {
                    var exited = _visibleParents.Pop();
                    Debug.Assert(exited.Function == target.Function);
                }
            }
        }
    }
}
