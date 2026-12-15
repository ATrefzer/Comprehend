using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace GraphFormats.PlantUml
{
    /// <summary>
    ///     API to build valid PlantUML sequence diagram text with strict identifier sanitization.
    /// </summary>
    public class PlantUmlBuilder : ISequenceDiagramBuilder
    {
        private static readonly HashSet<string> ReservedKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "participant", "boundary", "control", "entity", "database", "collections", "queue",
            "activate", "deactivate", "destroy", "create", "return",
            "alt", "else", "opt", "loop", "par", "break", "critical", "group", "box", "end",
            "note", "ref", "autonumber", "newpage", "title", "legend", "header", "footer",
            "skinparam", "hide", "show", "as", "of", "over", "left", "right"
        };

        private readonly HashSet<string> _usedAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Dictionary<string, string>> _categories = new Dictionary<string, Dictionary<string, string>>();

        // Ordered sequence operations (edges, activations, deactivations, object creations)
        private readonly List<Edge> _orderedEdge = new List<Edge>();
        private readonly bool _simplify;
        private readonly string _title;
        private readonly Dictionary<string, string> _typeToAlias = new Dictionary<string, string>();

        public PlantUmlBuilder(string title, bool simplify)
        {
            _simplify = simplify;
            _title = SanitizeIdentifier(title, "Diagram");
        }

        public void AddEdge(IFunctionPresentation sourceNode, IFunctionPresentation targetNode)
        {
            var edge = CreateEdge(sourceNode, targetNode);
            if (edge == null)
            {
                return;
            }

            _orderedEdge.Add(edge);
        }

        // Supported: color
        public void AddCategory(string category, string property, string value)
        {
            if (!_categories.TryGetValue(category, out var properties))
            {
                properties = new Dictionary<string, string>();
                _categories.Add(category, properties);
            }

            properties[property] = value;
        }

        public void Activate(IFunctionPresentation targetNode)
        {
            _orderedEdge.Add(CreateActivation(targetNode));
        }

        public void NewObject(IFunctionPresentation targetNode)
        {
            _orderedEdge.Add(CreateNewObject(targetNode));
        }

        public void Deactivate(IFunctionPresentation sourceNode)
        {
            _orderedEdge.Add(CreateDeactivation(sourceNode));
        }

        public void AddEdge(IFunctionPresentation sourceNode, IFunctionPresentation targetNode, string category)
        {
            var edge = CreateEdge(sourceNode, targetNode);
            if (edge == null)
            {
                return;
            }

            edge.Color = FindProperty(category, "color");
            _orderedEdge.Add(edge);
        }

        public string Build()
        {
            var writer = new StringBuilder();
            writer.AppendLine($"@startuml {_title}");
            writer.AppendLine("!theme plain");
            writer.AppendLine("hide footbox");

            if (_orderedEdge.Any())
            {
                foreach (var edge in _orderedEdge)
                {
                    if (edge.IsActivation)
                    {
                        if (!string.IsNullOrEmpty(edge.TargetType))
                        {
                            writer.AppendLine($"activate {edge.TargetType}");
                        }

                        continue;
                    }

                    if (edge.IsDeactivation)
                    {
                        if (!string.IsNullOrEmpty(edge.SourceType))
                        {
                            writer.AppendLine($"deactivate {edge.SourceType}");
                        }

                        continue;
                    }

                    if (edge.IsCreation)
                    {
                        if (!string.IsNullOrEmpty(edge.TargetType))
                        {
                            writer.AppendLine($"create {edge.TargetType}");
                        }
                    }
                    else
                    {
                        if (string.IsNullOrEmpty(edge.Color))
                        {
                            writer.AppendLine($"{edge.SourceType} -> {edge.TargetType} : {edge.TargetFunction}");
                        }
                        else
                        {
                            writer.AppendLine($"{edge.SourceType} -[{edge.Color}]-> {edge.TargetType} : {edge.TargetFunction}");
                        }
                    }
                }

                writer.AppendLine("@enduml");
            }

            return writer.ToString();
        }

        private string FindProperty(string category, string property)
        {
            if (_categories != null &&
                _categories.TryGetValue(category, out var properties) &&
                properties.TryGetValue(property, out var value))
            {
                return value;
            }

            return null;
        }

        private Edge CreateDeactivation(IFunctionPresentation sourceNode)
        {
            return new Edge
            {
                SourceType = MapTypeToAlias(sourceNode?.TypeName),
                IsDeactivation = true
            };
        }

        private Edge CreateActivation(IFunctionPresentation targetNode)
        {
            return new Edge
            {
                TargetType = MapTypeToAlias(targetNode?.TypeName),
                IsActivation = true
            };
        }

        private Edge CreateNewObject(IFunctionPresentation targetNode)
        {
            return new Edge
            {
                TargetType = MapTypeToAlias(targetNode?.TypeName),
                IsCreation = true
            };
        }

        private Edge CreateEdge(IFunctionPresentation sourceNode, IFunctionPresentation targetNode)
        {
            return new Edge
            {
                SourceType = MapTypeToAlias(sourceNode?.TypeName),
                TargetType = MapTypeToAlias(targetNode?.TypeName),
                TargetFunction = SanitizeMessage(targetNode?.Function)
            };
        }

        private string MapTypeToAlias(string rawType)
        {
            var key = string.IsNullOrWhiteSpace(rawType) ? string.Empty : rawType;
            if (_typeToAlias.TryGetValue(key, out var existing))
            {
                return existing;
            }

            var sanitizedFull = SanitizeIdentifier(key, "Global");
            string candidate = sanitizedFull;

            if (_simplify)
            {
                var lastDot = sanitizedFull.LastIndexOf('.');
                if (lastDot >= 0 && lastDot < sanitizedFull.Length - 1)
                {
                    var shortName = SanitizeIdentifier(sanitizedFull.Substring(lastDot + 1), "Global");
                    if (!_usedAliases.Contains(shortName))
                    {
                        candidate = shortName;
                    }
                }
            }

            // Guarantee uniqueness if two distinct raw types sanitize to the same identifier
            string uniqueAlias = candidate;
            int suffix = 2;
            while (!_usedAliases.Add(uniqueAlias))
            {
                uniqueAlias = $"{candidate}_{suffix++}";
            }

            _typeToAlias[key] = uniqueAlias;
            return uniqueAlias;
        }

        /// <summary>
        ///     Sanitizes any .NET / C++/CLI type name into a strict PlantUML participant identifier:
        ///     only ASCII letters, digits, '_', and single internal '.'; non-empty; never starts with a digit;
        ///     never collides with reserved PlantUML keywords.
        /// </summary>
        public static string SanitizeIdentifier(string input, string fallback = "Global")
        {
            if (string.IsNullOrWhiteSpace(input))
            {
                return fallback;
            }

            var sb = new StringBuilder(input.Length);
            bool lastWasUnderscore = false;
            bool lastWasDot = false;

            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                bool isAsciiLetter = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
                bool isAsciiDigit = c >= '0' && c <= '9';

                if (isAsciiLetter || isAsciiDigit)
                {
                    sb.Append(c);
                    lastWasUnderscore = false;
                    lastWasDot = false;
                }
                else if (c == '.')
                {
                    // Allow single internal dots (namespace separators), avoid leading/consecutive dots
                    if (sb.Length > 0 && !lastWasDot)
                    {
                        sb.Append('.');
                        lastWasDot = true;
                        lastWasUnderscore = false;
                    }
                }
                else
                {
                    // Replace ::, ^, spaces, <, >, `, -, +, *, &, [, ], (, ), etc. with a single '_'
                    if (!lastWasUnderscore)
                    {
                        sb.Append('_');
                        lastWasUnderscore = true;
                        lastWasDot = false;
                    }
                }
            }

            // Trim trailing dots or trailing underscores (when a stem exists)
            while (sb.Length > 0 && sb[sb.Length - 1] == '.')
            {
                sb.Length--;
            }
            if (sb.Length > 1 && sb[sb.Length - 1] == '_')
            {
                sb.Length--;
            }

            // Check if only underscores/dots remain
            bool hasAlnum = false;
            for (int i = 0; i < sb.Length; i++)
            {
                char c = sb[i];
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                {
                    hasAlnum = true;
                    break;
                }
            }

            if (!hasAlnum)
            {
                return fallback;
            }

            string result = sb.ToString();

            if (result[0] >= '0' && result[0] <= '9')
            {
                result = "_" + result;
            }

            if (ReservedKeywords.Contains(result))
            {
                result = "_" + result;
            }

            return result;
        }

        /// <summary>
        ///     Sanitizes a method name used as a PlantUML message label (after ':').
        ///     Strips newlines and characters that trigger PlantUML Creole/HTML tag parsing.
        /// </summary>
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
                else if (c == '`' || c == '<' || c == '>' || c == '\\')
                {
                    sb.Append('_');
                }
                else
                {
                    sb.Append(c);
                }
            }

            var clean = sb.ToString().Replace("->", "_").Replace("<-", "_").Trim();
            return string.IsNullOrEmpty(clean) ? "unknown" : clean;
        }

        private class Edge
        {
            public string TargetFunction { get; set; }
            public string TargetType { get; set; }
            public string SourceType { get; set; }

            // Optional
            public string Color { get; set; }
            public bool IsActivation { get; set; }
            public bool IsDeactivation { get; set; }
            public bool IsCreation { get; set; }
        }
    }
}
