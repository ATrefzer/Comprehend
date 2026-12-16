using System;
using System.Collections.Generic;
using System.Text;

namespace SequenceTraceExplorer.Diagrams
{
    /// <summary>
    ///     Builds Mermaid sequenceDiagram syntax for pasting into Markdown documentation
    ///     (GitHub, GitLab, Azure DevOps, Obsidian, Notion, VS Code).
    /// </summary>
    public sealed class MermaidSequenceBuilder : ISequenceDiagramBuilder
    {
        private readonly bool _simplify;
        private readonly string _title;
        private readonly List<Op> _ops = new List<Op>();
        private readonly Dictionary<string, ParticipantInfo> _typeToParticipant = new Dictionary<string, ParticipantInfo>();
        private readonly HashSet<string> _usedShortLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _createdIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _referencedBeforeCreate = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<ParticipantInfo> _participantOrder = new List<ParticipantInfo>();

        public MermaidSequenceBuilder(string title, bool simplify)
        {
            _title = string.IsNullOrWhiteSpace(title) ? string.Empty : SanitizeLabel(title);
            _simplify = simplify;
        }

        public void AddCategory(string category, string property, string value)
        {
            // Indirect calls use dashed arrows (-->>) natively.
        }

        public void AddEdge(IFunctionPresentation sourceNode, IFunctionPresentation targetNode)
        {
            AddEdge(sourceNode, targetNode, null);
        }

        public void AddEdge(IFunctionPresentation sourceNode, IFunctionPresentation targetNode, string category)
        {
            var src = GetOrCreateParticipant(sourceNode?.TypeName);
            var dst = GetOrCreateParticipant(targetNode?.TypeName);
            _referencedBeforeCreate.Add(src.Id);
            _referencedBeforeCreate.Add(dst.Id);
            _ops.Add(new Op
            {
                Kind = OpKind.Call,
                SourceId = src.Id,
                TargetId = dst.Id,
                Message = SanitizeMessage(targetNode?.Function),
                IsIndirect = string.Equals(category, "indirect", StringComparison.OrdinalIgnoreCase)
            });
        }

        public void Activate(IFunctionPresentation targetNode)
        {
            var dst = GetOrCreateParticipant(targetNode?.TypeName);
            _referencedBeforeCreate.Add(dst.Id);
            _ops.Add(new Op
            {
                Kind = OpKind.Activate,
                TargetId = dst.Id
            });
        }

        public void Deactivate(IFunctionPresentation sourceNode)
        {
            var src = GetOrCreateParticipant(sourceNode?.TypeName);
            _referencedBeforeCreate.Add(src.Id);
            _ops.Add(new Op
            {
                Kind = OpKind.Deactivate,
                SourceId = src.Id
            });
        }

        public void NewObject(IFunctionPresentation targetNode)
        {
            var dst = GetOrCreateParticipant(targetNode?.TypeName);

            // Mermaid allows 'create participant X' only once and only if X has not been referenced earlier.
            if (_createdIds.Contains(dst.Id) || _referencedBeforeCreate.Contains(dst.Id))
            {
                return;
            }

            _createdIds.Add(dst.Id);
            _ops.Add(new Op
            {
                Kind = OpKind.Create,
                TargetId = dst.Id,
                TargetLabel = dst.Label
            });
        }

        public string Build()
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(_title))
            {
                sb.AppendLine("---");
                sb.AppendLine($"title: {_title}");
                sb.AppendLine("---");
            }

            sb.AppendLine("sequenceDiagram");

            foreach (var p in _participantOrder)
            {
                if (_createdIds.Contains(p.Id))
                {
                    continue;
                }

                string kind = string.Equals(p.Label, "Actor", StringComparison.OrdinalIgnoreCase)
                    ? "actor"
                    : "participant";
                sb.AppendLine($"    {kind} {p.Id} as {p.Label}");
            }

            var activeDepth = new Dictionary<string, int>(StringComparer.Ordinal);

            for (int i = 0; i < _ops.Count; i++)
            {
                var op = _ops[i];

                // Skip empty leaf activate+deactivate pairs (no nested calls inside)
                if (op.Kind == OpKind.Activate &&
                    i + 1 < _ops.Count &&
                    _ops[i + 1].Kind == OpKind.Deactivate &&
                    _ops[i + 1].SourceId == op.TargetId)
                {
                    i++;
                    continue;
                }

                switch (op.Kind)
                {
                    case OpKind.Create:
                        sb.AppendLine($"    create participant {op.TargetId} as {op.TargetLabel}");
                        break;
                    case OpKind.Call:
                        string arrow = op.IsIndirect ? "-->>" : "->>";
                        sb.AppendLine($"    {op.SourceId}{arrow}{op.TargetId}: {op.Message}");
                        break;
                    case OpKind.Activate:
                        activeDepth.TryGetValue(op.TargetId, out int cur);
                        activeDepth[op.TargetId] = cur + 1;
                        sb.AppendLine($"    activate {op.TargetId}");
                        break;
                    case OpKind.Deactivate:
                        if (activeDepth.TryGetValue(op.SourceId, out int depth) && depth > 0)
                        {
                            activeDepth[op.SourceId] = depth - 1;
                            sb.AppendLine($"    deactivate {op.SourceId}");
                        }
                        break;
                }
            }

            return sb.ToString();
        }

        private ParticipantInfo GetOrCreateParticipant(string rawType)
        {
            var key = string.IsNullOrWhiteSpace(rawType) ? string.Empty : rawType;
            if (_typeToParticipant.TryGetValue(key, out var existing))
            {
                return existing;
            }

            string displayLabel = string.IsNullOrWhiteSpace(key) ? "Global" : key;
            if (_simplify)
            {
                int lastDot = displayLabel.LastIndexOf('.');
                if (lastDot >= 0 && lastDot < displayLabel.Length - 1)
                {
                    var shortName = displayLabel.Substring(lastDot + 1);
                    if (_usedShortLabels.Add(shortName))
                    {
                        displayLabel = shortName;
                    }
                }
            }

            var info = new ParticipantInfo
            {
                Id = $"P{_participantOrder.Count}",
                Label = SanitizeLabel(displayLabel)
            };

            _typeToParticipant[key] = info;
            _participantOrder.Add(info);
            return info;
        }

        public static string SanitizeLabel(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return "Global";
            }

            var sb = new StringBuilder(input.Length);
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (c == '\r' || c == '\n' || c == '\t')
                {
                    sb.Append(' ');
                }
                else if (c == ';' || c == '#' || c == ':' || c == '<' || c == '>' || c == '"')
                {
                    sb.Append('_');
                }
                else
                {
                    sb.Append(c);
                }
            }

            var clean = sb.ToString().Trim();
            return string.IsNullOrEmpty(clean) ? "Global" : clean;
        }

        public static string SanitizeMessage(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return "unknown";
            }

            var sb = new StringBuilder(input.Length);
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (c == '\r' || c == '\n' || c == '\t')
                {
                    sb.Append(' ');
                }
                else if (c == ';' || c == '#' || c == '<' || c == '>')
                {
                    sb.Append('_');
                }
                else
                {
                    sb.Append(c);
                }
            }

            var clean = sb.ToString().Trim();
            return string.IsNullOrEmpty(clean) ? "unknown" : clean;
        }

        private enum OpKind
        {
            Call,
            Activate,
            Deactivate,
            Create
        }

        private sealed class ParticipantInfo
        {
            public string Id { get; set; }
            public string Label { get; set; }
        }

        private sealed class Op
        {
            public OpKind Kind { get; set; }
            public string SourceId { get; set; }
            public string TargetId { get; set; }
            public string TargetLabel { get; set; }
            public string Message { get; set; }
            public bool IsIndirect { get; set; }
        }
    }
}
