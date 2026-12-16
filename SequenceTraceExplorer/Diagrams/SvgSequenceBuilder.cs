using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SequenceTraceExplorer.Diagrams
{
    /// <summary>
    ///     Native, dependency-free UML Sequence Diagram SVG renderer styled after PlantUML plain monochrome.
    ///     Supports crisp stacked activation bars (including leaf activations), dynamic ctor participant boxes,
    ///     self-calls, dashed indirect calls, automatic column sizing, full-name tooltips, and arbitrary vertical heights.
    /// </summary>
    public sealed class SvgSequenceBuilder : ISequenceDiagramBuilder
    {
        private const double MarginX = 24;
        private const double MarginTop = 18;
        private const double MarginBottom = 24;
        private const double TitleHeight = 30;
        private const double BoxHeight = 34;
        private const double BoxPadX = 14;
        private const double MinBoxWidth = 80;
        private const double MaxBoxWidth = 300;
        private const double ActorWidth = 56;
        private const double ActorHeaderHeight = 52;
        private const double MinColumnGap = 28;
        private const double MaxAutoColumnGap = 320;
        private const double ActivationWidth = 10;
        private const double ActivationNestOffset = 5;
        private const double LeafActivationHeight = 14;
        private const double CallRowStep = 30;
        private const double LeafRowStep = 34;
        private const double SelfCallLoopWidth = 34;
        private const double SelfCallLoopHeight = 16;
        private const double SelfCallRowStep = 44;
        private const double SelfCallLeafRowStep = 48;

        private readonly string _title;
        private readonly bool _simplify;
        private readonly List<Op> _ops = new List<Op>();
        private readonly Dictionary<string, Participant> _typeToParticipant = new Dictionary<string, Participant>();
        private readonly List<Participant> _participants = new List<Participant>();
        private readonly HashSet<string> _usedShortLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<int> _referencedBeforeCreate = new HashSet<int>();

        public SvgSequenceBuilder(string title, bool simplify)
        {
            _title = title?.Trim() ?? string.Empty;
            _simplify = simplify;
        }

        public void AddCategory(string category, string property, string value)
        {
            // Indirect calls are rendered with dashed arrows natively.
        }

        public void AddEdge(IFunctionPresentation sourceNode, IFunctionPresentation targetNode)
        {
            AddEdge(sourceNode, targetNode, null);
        }

        public void AddEdge(IFunctionPresentation sourceNode, IFunctionPresentation targetNode, string category)
        {
            var src = GetOrCreateParticipant(sourceNode?.TypeName);
            var dst = GetOrCreateParticipant(targetNode?.TypeName);
            _referencedBeforeCreate.Add(src.Index);
            _referencedBeforeCreate.Add(dst.Index);

            string rawMsg = string.IsNullOrWhiteSpace(targetNode?.Function) ? "unknown" : targetNode.Function.Trim();
            _ops.Add(new Op
            {
                Kind = OpKind.Call,
                SourceIndex = src.Index,
                TargetIndex = dst.Index,
                Message = rawMsg,
                IsIndirect = string.Equals(category, "indirect", StringComparison.OrdinalIgnoreCase)
            });
        }

        public void Activate(IFunctionPresentation node)
        {
            var p = GetOrCreateParticipant(node?.TypeName);
            _referencedBeforeCreate.Add(p.Index);
            _ops.Add(new Op
            {
                Kind = OpKind.Activate,
                TargetIndex = p.Index
            });
        }

        public void Deactivate(IFunctionPresentation node)
        {
            var p = GetOrCreateParticipant(node?.TypeName);
            _referencedBeforeCreate.Add(p.Index);
            _ops.Add(new Op
            {
                Kind = OpKind.Deactivate,
                SourceIndex = p.Index
            });
        }

        public void NewObject(IFunctionPresentation targetNode)
        {
            var dst = GetOrCreateParticipant(targetNode?.TypeName);

            // Only draw dynamic creation box on first appearance before any prior reference.
            if (dst.IsDynamic || _referencedBeforeCreate.Contains(dst.Index))
            {
                return;
            }

            dst.IsDynamic = true;
            _ops.Add(new Op
            {
                Kind = OpKind.Create,
                TargetIndex = dst.Index
            });
        }

        public string Build()
        {
            if (_participants.Count == 0)
            {
                return BuildEmptySvg();
            }

            // 1. Measure participant boxes and compute column X coordinates
            double[] centerX = ComputeColumnPositions(out double diagramRight);

            // 2. Layout vertical Y coordinates, activation bars, arrows, and dynamic ctor boxes
            bool hasTitle = !string.IsNullOrEmpty(_title);
            double headerTop = MarginTop + (hasTitle ? TitleHeight : 0);
            bool hasActor = false;
            for (int i = 0; i < _participants.Count; i++)
            {
                if (_participants[i].IsActor && !_participants[i].IsDynamic)
                {
                    hasActor = true;
                    break;
                }
            }

            double headerBlockHeight = hasActor ? ActorHeaderHeight : BoxHeight;
            double headerBottom = headerTop + headerBlockHeight;

            for (int i = 0; i < _participants.Count; i++)
            {
                _participants[i].LifelineStartY = headerBottom;
            }

            var activeStacks = new Stack<ActiveBar>[_participants.Count];
            for (int i = 0; i < _participants.Count; i++)
            {
                activeStacks[i] = new Stack<ActiveBar>();
            }

            var completedBars = new List<ActiveBar>();
            var arrows = new List<DrawnArrow>();

            double y = headerBottom + 28;
            double lastContentBottom = headerBottom + 16;

            for (int i = 0; i < _ops.Count; i++)
            {
                var op = _ops[i];

                if (op.Kind == OpKind.Create)
                {
                    var created = _participants[op.TargetIndex];

                    // Pair Create with its immediately following constructor Call when present
                    if (i + 1 < _ops.Count &&
                        _ops[i + 1].Kind == OpKind.Call &&
                        _ops[i + 1].TargetIndex == op.TargetIndex)
                    {
                        var callOp = _ops[++i];
                        double minBoxTop = lastContentBottom + 10;
                        double boxTop = Math.Max(y - BoxHeight / 2.0, minBoxTop);
                        double arrowY = boxTop + BoxHeight / 2.0;

                        created.CreatedBoxTopY = boxTop;
                        created.LifelineStartY = boxTop + BoxHeight;

                        bool goingRight = callOp.TargetIndex >= callOp.SourceIndex;
                        double srcX = GetSourceDockX(callOp.SourceIndex, goingRight, centerX, activeStacks);
                        double dstX = goingRight
                            ? centerX[created.Index] - created.BoxWidth / 2.0
                            : centerX[created.Index] + created.BoxWidth / 2.0;

                        arrows.Add(new DrawnArrow
                        {
                            SourceIndex = callOp.SourceIndex,
                            TargetIndex = callOp.TargetIndex,
                            X1 = srcX,
                            X2 = dstX,
                            Y = arrowY,
                            Message = callOp.Message,
                            IsIndirect = callOp.IsIndirect,
                            IsSelfCall = false
                        });

                        lastContentBottom = boxTop + BoxHeight;
                        y = lastContentBottom + 24;
                    }
                    else
                    {
                        double boxTop = Math.Max(y - BoxHeight / 2.0, lastContentBottom + 10);
                        created.CreatedBoxTopY = boxTop;
                        created.LifelineStartY = boxTop + BoxHeight;
                        lastContentBottom = boxTop + BoxHeight;
                        y = lastContentBottom + 20;
                    }

                    continue;
                }

                if (op.Kind == OpKind.Call)
                {
                    // Look ahead for paired Activate (and optional immediate Deactivate = leaf activation)
                    bool activatesTarget =
                        i + 1 < _ops.Count &&
                        _ops[i + 1].Kind == OpKind.Activate &&
                        _ops[i + 1].TargetIndex == op.TargetIndex;

                    bool isLeafActivation =
                        activatesTarget &&
                        i + 2 < _ops.Count &&
                        _ops[i + 2].Kind == OpKind.Deactivate &&
                        _ops[i + 2].SourceIndex == op.TargetIndex;

                    if (activatesTarget)
                    {
                        i++;
                    }
                    if (isLeafActivation)
                    {
                        i++;
                    }

                    if (op.SourceIndex == op.TargetIndex)
                    {
                        // Self-call loop on the right side of the participant's lifeline/bar
                        double callY = Math.Max(y, lastContentBottom + 18);
                        double srcX = GetSourceDockX(op.SourceIndex, goingRight: true, centerX, activeStacks);
                        double returnY = callY + SelfCallLoopHeight;

                        ActiveBar newBar = null;
                        if (activatesTarget)
                        {
                            int depth = activeStacks[op.TargetIndex].Count;
                            newBar = new ActiveBar
                            {
                                ParticipantIndex = op.TargetIndex,
                                Depth = depth,
                                StartY = returnY
                            };
                            activeStacks[op.TargetIndex].Push(newBar);
                        }

                        double dstX = GetTargetDockX(op.TargetIndex, comingFromRight: true, centerX, activeStacks);

                        arrows.Add(new DrawnArrow
                        {
                            SourceIndex = op.SourceIndex,
                            TargetIndex = op.TargetIndex,
                            X1 = srcX,
                            X2 = dstX,
                            Y = callY,
                            Message = op.Message,
                            IsIndirect = op.IsIndirect,
                            IsSelfCall = true
                        });

                        if (isLeafActivation && newBar != null)
                        {
                            activeStacks[op.TargetIndex].Pop();
                            newBar.EndY = returnY + LeafActivationHeight;
                            completedBars.Add(newBar);
                            lastContentBottom = newBar.EndY;
                            y = callY + SelfCallLeafRowStep;
                        }
                        else
                        {
                            lastContentBottom = returnY;
                            y = callY + SelfCallRowStep;
                        }
                    }
                    else
                    {
                        double callY = Math.Max(y, lastContentBottom + 18);
                        bool goingRight = op.TargetIndex > op.SourceIndex;
                        double srcX = GetSourceDockX(op.SourceIndex, goingRight, centerX, activeStacks);

                        ActiveBar newBar = null;
                        if (activatesTarget)
                        {
                            int depth = activeStacks[op.TargetIndex].Count;
                            newBar = new ActiveBar
                            {
                                ParticipantIndex = op.TargetIndex,
                                Depth = depth,
                                StartY = callY
                            };
                            activeStacks[op.TargetIndex].Push(newBar);
                        }

                        double dstX = GetTargetDockX(op.TargetIndex, comingFromRight: !goingRight, centerX, activeStacks);

                        arrows.Add(new DrawnArrow
                        {
                            SourceIndex = op.SourceIndex,
                            TargetIndex = op.TargetIndex,
                            X1 = srcX,
                            X2 = dstX,
                            Y = callY,
                            Message = op.Message,
                            IsIndirect = op.IsIndirect,
                            IsSelfCall = false
                        });

                        if (isLeafActivation && newBar != null)
                        {
                            activeStacks[op.TargetIndex].Pop();
                            newBar.EndY = callY + LeafActivationHeight;
                            completedBars.Add(newBar);
                            lastContentBottom = newBar.EndY;
                            y = callY + LeafRowStep;
                        }
                        else
                        {
                            lastContentBottom = callY;
                            y = callY + CallRowStep;
                        }
                    }

                    continue;
                }

                if (op.Kind == OpKind.Activate)
                {
                    int depth = activeStacks[op.TargetIndex].Count;
                    activeStacks[op.TargetIndex].Push(new ActiveBar
                    {
                        ParticipantIndex = op.TargetIndex,
                        Depth = depth,
                        StartY = y
                    });
                    continue;
                }

                if (op.Kind == OpKind.Deactivate)
                {
                    var stack = activeStacks[op.SourceIndex];
                    if (stack.Count > 0)
                    {
                        var bar = stack.Pop();
                        double endY = Math.Max(bar.StartY + LeafActivationHeight, lastContentBottom + 8);
                        bar.EndY = endY;
                        completedBars.Add(bar);
                        lastContentBottom = Math.Max(lastContentBottom, endY);
                        y = Math.Max(y, endY + 18);
                    }
                }
            }

            // Defensively close any bars left open (e.g. truncated traces)
            for (int p = 0; p < activeStacks.Length; p++)
            {
                while (activeStacks[p].Count > 0)
                {
                    var bar = activeStacks[p].Pop();
                    bar.EndY = Math.Max(bar.StartY + LeafActivationHeight, lastContentBottom + 8);
                    completedBars.Add(bar);
                    lastContentBottom = Math.Max(lastContentBottom, bar.EndY);
                }
            }

            // Ensure right-most self-call labels fit inside SVG width
            double extraRight = 0;
            for (int i = 0; i < arrows.Count; i++)
            {
                var a = arrows[i];
                if (a.IsSelfCall)
                {
                    double labelRight = a.X1 + 6 + EstimateTextWidth(a.Message, 12) + 20;
                    double loopRight = Math.Max(a.X1, a.X2) + SelfCallLoopWidth + 16;
                    extraRight = Math.Max(extraRight, Math.Max(labelRight, loopRight) - diagramRight);
                }
            }

            double footerTop = Math.Max(lastContentBottom + 24, headerBottom + 48);
            double minTitleWidth = hasTitle ? EstimateTextWidth(_title, 16) + MarginX * 2 : 0;
            double totalWidth = Math.Ceiling(Math.Max(diagramRight + extraRight + MarginX, minTitleWidth));
            double totalHeight = Math.Ceiling(footerTop + headerBlockHeight + MarginBottom);

            // Sort activation bars by Depth ascending so nested bars render cleanly on top
            completedBars.Sort((a, b) =>
            {
                int d = a.Depth.CompareTo(b.Depth);
                return d != 0 ? d : a.StartY.CompareTo(b.StartY);
            });

            // 3. Emit SVG
            var sb = new StringBuilder(Math.Max(4096, arrows.Count * 220 + _participants.Count * 320));
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
            sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"").Append(Fmt(totalWidth))
              .Append("\" height=\"").Append(Fmt(totalHeight))
              .Append("\" viewBox=\"0 0 ").Append(Fmt(totalWidth)).Append(' ').Append(Fmt(totalHeight))
              .Append("\" data-header-top=\"").Append(Fmt(headerTop))
              .Append("\" data-header-height=\"").Append(Fmt(headerBlockHeight)).Append("\">\n");

            AppendDefsAndStyle(sb);

            // Crisp white canvas background
            sb.Append("  <rect x=\"0\" y=\"0\" width=\"").Append(Fmt(totalWidth))
              .Append("\" height=\"").Append(Fmt(totalHeight))
              .Append("\" fill=\"#ffffff\"/>\n");

            if (hasTitle)
            {
                sb.Append("  <text class=\"seq-title\" x=\"").Append(Fmt(totalWidth / 2.0))
                  .Append("\" y=\"").Append(Fmt(MarginTop + 18)).Append("\">")
                  .Append(EscapeXml(_title)).Append("</text>\n");
            }

            // Layer 1: Lifelines
            sb.Append("  <g class=\"seq-lifelines\">\n");
            for (int i = 0; i < _participants.Count; i++)
            {
                var p = _participants[i];
                double lx = centerX[i];
                double y1 = p.LifelineStartY;
                double y2 = footerTop;
                if (y2 > y1)
                {
                    sb.Append("    <line class=\"lifeline\" x1=\"").Append(Fmt(lx))
                      .Append("\" y1=\"").Append(Fmt(y1))
                      .Append("\" x2=\"").Append(Fmt(lx))
                      .Append("\" y2=\"").Append(Fmt(y2)).Append("\"/>\n");
                }
            }
            sb.Append("  </g>\n");

            // Layer 2: Activation bars
            sb.Append("  <g class=\"seq-activations\">\n");
            for (int i = 0; i < completedBars.Count; i++)
            {
                var bar = completedBars[i];
                double bx = GetBarLeftX(bar.ParticipantIndex, bar.Depth, centerX);
                double bh = Math.Max(4, bar.EndY - bar.StartY);
                sb.Append("    <rect class=\"activation\" x=\"").Append(Fmt(bx))
                  .Append("\" y=\"").Append(Fmt(bar.StartY))
                  .Append("\" width=\"").Append(Fmt(ActivationWidth))
                  .Append("\" height=\"").Append(Fmt(bh)).Append("\"/>\n");
            }
            sb.Append("  </g>\n");

            // Layer 3: Dynamic constructor creation boxes
            sb.Append("  <g class=\"seq-created\">\n");
            for (int i = 0; i < _participants.Count; i++)
            {
                var p = _participants[i];
                if (p.IsDynamic)
                {
                    AppendParticipantBox(sb, p, centerX[i], p.CreatedBoxTopY, BoxHeight);
                }
            }
            sb.Append("  </g>\n");

            // Layer 4: Messages & Arrows
            sb.Append("  <g class=\"seq-messages\">\n");
            for (int i = 0; i < arrows.Count; i++)
            {
                AppendArrow(sb, arrows[i], centerX);
            }
            sb.Append("  </g>\n");

            // Layer 5: Bottom Footer Boxes (mirror participants)
            sb.Append("  <g class=\"seq-footers\">\n");
            for (int i = 0; i < _participants.Count; i++)
            {
                var p = _participants[i];
                if (p.IsActor)
                {
                    AppendActorFigure(sb, p, centerX[i], footerTop);
                }
                else
                {
                    AppendParticipantBox(sb, p, centerX[i], footerTop, BoxHeight);
                }
            }
            sb.Append("  </g>\n");

            // Layer 6: Top Header Boxes (last so sticky-header transform in DiagramViewer floats cleanly above everything!)
            sb.Append("  <g class=\"seq-headers\">\n");
            for (int i = 0; i < _participants.Count; i++)
            {
                var p = _participants[i];
                if (p.IsDynamic)
                {
                    continue;
                }

                if (p.IsActor)
                {
                    AppendActorFigure(sb, p, centerX[i], headerTop);
                }
                else
                {
                    double boxTop = headerBottom - BoxHeight;
                    AppendParticipantBox(sb, p, centerX[i], boxTop, BoxHeight);
                }
            }
            sb.Append("  </g>\n");

            sb.Append("</svg>\n");
            return sb.ToString();
        }

        private string BuildEmptySvg()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                   "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"360\" height=\"80\" viewBox=\"0 0 360 80\">" +
                   "<rect width=\"360\" height=\"80\" fill=\"#ffffff\"/>" +
                   "<text x=\"180\" y=\"45\" text-anchor=\"middle\" font-family=\"Segoe UI, Arial, sans-serif\" font-size=\"13\" fill=\"#555555\">No calls selected for diagram.</text>" +
                   "</svg>\n";
        }

        private double[] ComputeColumnPositions(out double diagramRight)
        {
            int n = _participants.Count;
            for (int i = 0; i < n; i++)
            {
                var p = _participants[i];
                if (p.IsActor)
                {
                    p.BoxWidth = ActorWidth;
                    p.DisplayLabel = "Actor";
                }
                else
                {
                    double rawTextW = EstimateTextWidth(p.ShortOrFullLabel, 12.5);
                    double desiredW = Math.Max(MinBoxWidth, rawTextW + BoxPadX * 2);
                    if (desiredW > MaxBoxWidth)
                    {
                        p.BoxWidth = MaxBoxWidth;
                        p.DisplayLabel = TruncateToWidth(p.ShortOrFullLabel, MaxBoxWidth - BoxPadX * 2, 12.5);
                    }
                    else
                    {
                        p.BoxWidth = desiredW;
                        p.DisplayLabel = p.ShortOrFullLabel;
                    }
                }
            }

            // Minimum center-to-center distance between adjacent columns i and i+1
            var gaps = new double[Math.Max(0, n - 1)];
            for (int i = 0; i < n - 1; i++)
            {
                gaps[i] = _participants[i].BoxWidth / 2.0 + _participants[i + 1].BoxWidth / 2.0 + MinColumnGap;
            }

            // Expand gaps to comfortably fit message labels between columns
            for (int i = 0; i < _ops.Count; i++)
            {
                var op = _ops[i];
                if (op.Kind != OpKind.Call)
                {
                    continue;
                }

                double msgWidth = EstimateTextWidth(op.Message, 12) + 32;
                if (op.SourceIndex == op.TargetIndex)
                {
                    if (op.SourceIndex < n - 1)
                    {
                        double needed = Math.Min(msgWidth + SelfCallLoopWidth, MaxAutoColumnGap);
                        if (gaps[op.SourceIndex] < needed)
                        {
                            gaps[op.SourceIndex] = needed;
                        }
                    }
                    continue;
                }

                int left = Math.Min(op.SourceIndex, op.TargetIndex);
                int right = Math.Max(op.SourceIndex, op.TargetIndex);
                int span = right - left;

                double cappedNeed = Math.Min(msgWidth, MaxAutoColumnGap * span);
                double currentSpan = 0;
                for (int g = left; g < right; g++)
                {
                    currentSpan += gaps[g];
                }

                if (currentSpan < cappedNeed)
                {
                    double addPerGap = (cappedNeed - currentSpan) / span;
                    for (int g = left; g < right; g++)
                    {
                        gaps[g] += addPerGap;
                    }
                }
            }

            var centerX = new double[n];
            centerX[0] = MarginX + _participants[0].BoxWidth / 2.0;
            for (int i = 1; i < n; i++)
            {
                centerX[i] = centerX[i - 1] + gaps[i - 1];
            }

            diagramRight = centerX[n - 1] + _participants[n - 1].BoxWidth / 2.0;
            return centerX;
        }

        private static double GetBarLeftX(int participantIndex, int depth, double[] centerX)
        {
            return centerX[participantIndex] - ActivationWidth / 2.0 + depth * ActivationNestOffset;
        }

        private static double GetSourceDockX(int participantIndex, bool goingRight, double[] centerX, Stack<ActiveBar>[] activeStacks)
        {
            var stack = activeStacks[participantIndex];
            if (stack.Count == 0)
            {
                return centerX[participantIndex];
            }

            double left = GetBarLeftX(participantIndex, stack.Peek().Depth, centerX);
            return goingRight ? left + ActivationWidth : left;
        }

        private static double GetTargetDockX(int participantIndex, bool comingFromRight, double[] centerX, Stack<ActiveBar>[] activeStacks)
        {
            var stack = activeStacks[participantIndex];
            if (stack.Count == 0)
            {
                return centerX[participantIndex];
            }

            double left = GetBarLeftX(participantIndex, stack.Peek().Depth, centerX);
            return comingFromRight ? left + ActivationWidth : left;
        }

        private static void AppendDefsAndStyle(StringBuilder sb)
        {
            sb.Append("  <defs>\n");
            sb.Append("    <marker id=\"arrow\" viewBox=\"0 0 10 8\" refX=\"9.5\" refY=\"4\" markerWidth=\"8\" markerHeight=\"6.5\" orient=\"auto\">\n");
            sb.Append("      <path d=\"M 0 0.5 L 10 4 L 0 7.5 Z\" fill=\"#111111\"/>\n");
            sb.Append("    </marker>\n");
            sb.Append("    <marker id=\"arrow-indirect\" viewBox=\"0 0 10 8\" refX=\"9.5\" refY=\"4\" markerWidth=\"8\" markerHeight=\"6.5\" orient=\"auto\">\n");
            sb.Append("      <path d=\"M 0 0.5 L 10 4 L 0 7.5 Z\" fill=\"#444444\"/>\n");
            sb.Append("    </marker>\n");
            sb.Append("  </defs>\n");
            sb.Append("  <style>\n");
            sb.Append("    text { font-family: \"Segoe UI\", Arial, sans-serif; }\n");
            sb.Append("    .seq-title { font-size: 16px; font-weight: 600; fill: #111111; text-anchor: middle; }\n");
            sb.Append("    .participant-box { fill: #ffffff; stroke: #111111; stroke-width: 1.25; }\n");
            sb.Append("    .participant-label { font-size: 12.5px; font-weight: 500; fill: #111111; text-anchor: middle; dominant-baseline: central; }\n");
            sb.Append("    .actor-stroke { fill: #ffffff; stroke: #111111; stroke-width: 1.3; stroke-linecap: round; }\n");
            sb.Append("    .lifeline { stroke: #555555; stroke-width: 1; stroke-dasharray: 4 4; }\n");
            sb.Append("    .activation { fill: #eeeeee; stroke: #111111; stroke-width: 1; }\n");
            sb.Append("    .msg-line { fill: none; stroke: #111111; stroke-width: 1.2; }\n");
            sb.Append("    .msg-line-indirect { fill: none; stroke: #444444; stroke-width: 1.15; stroke-dasharray: 5 3; }\n");
            sb.Append("    .msg-label { font-size: 12px; fill: #111111; paint-order: stroke; stroke: #ffffff; stroke-width: 3.5px; stroke-linejoin: round; }\n");
            sb.Append("  </style>\n");
        }

        private static void AppendParticipantBox(StringBuilder sb, Participant p, double cx, double topY, double height)
        {
            double x = cx - p.BoxWidth / 2.0;
            sb.Append("    <g class=\"participant\"><title>").Append(EscapeXml(p.FullName)).Append("</title>");
            sb.Append("<rect class=\"participant-box\" x=\"").Append(Fmt(x))
              .Append("\" y=\"").Append(Fmt(topY))
              .Append("\" width=\"").Append(Fmt(p.BoxWidth))
              .Append("\" height=\"").Append(Fmt(height))
              .Append("\" rx=\"3\" ry=\"3\"/>");
            sb.Append("<text class=\"participant-label\" x=\"").Append(Fmt(cx))
              .Append("\" y=\"").Append(Fmt(topY + height / 2.0)).Append("\">")
              .Append(EscapeXml(p.DisplayLabel)).Append("</text></g>\n");
        }

        private static void AppendActorFigure(StringBuilder sb, Participant p, double cx, double topY)
        {
            // Clean white backdrop rect behind actor so sticky header hides scrolling lines behind it
            double bgX = cx - ActorWidth / 2.0;
            sb.Append("    <g class=\"participant actor\"><title>").Append(EscapeXml(p.FullName)).Append("</title>");
            sb.Append("<rect x=\"").Append(Fmt(bgX)).Append("\" y=\"").Append(Fmt(topY))
              .Append("\" width=\"").Append(Fmt(ActorWidth)).Append("\" height=\"").Append(Fmt(ActorHeaderHeight))
              .Append("\" fill=\"#ffffff\" fill-opacity=\"0.95\"/>");
            sb.Append("<circle class=\"actor-stroke\" cx=\"").Append(Fmt(cx)).Append("\" cy=\"").Append(Fmt(topY + 9)).Append("\" r=\"6\"/>");
            sb.Append("<line class=\"actor-stroke\" x1=\"").Append(Fmt(cx)).Append("\" y1=\"").Append(Fmt(topY + 15))
              .Append("\" x2=\"").Append(Fmt(cx)).Append("\" y2=\"").Append(Fmt(topY + 29)).Append("\"/>");
            sb.Append("<line class=\"actor-stroke\" x1=\"").Append(Fmt(cx - 10)).Append("\" y1=\"").Append(Fmt(topY + 20))
              .Append("\" x2=\"").Append(Fmt(cx + 10)).Append("\" y2=\"").Append(Fmt(topY + 20)).Append("\"/>");
            sb.Append("<line class=\"actor-stroke\" x1=\"").Append(Fmt(cx)).Append("\" y1=\"").Append(Fmt(topY + 29))
              .Append("\" x2=\"").Append(Fmt(cx - 8)).Append("\" y2=\"").Append(Fmt(topY + 37)).Append("\"/>");
            sb.Append("<line class=\"actor-stroke\" x1=\"").Append(Fmt(cx)).Append("\" y1=\"").Append(Fmt(topY + 29))
              .Append("\" x2=\"").Append(Fmt(cx + 8)).Append("\" y2=\"").Append(Fmt(topY + 37)).Append("\"/>");
            sb.Append("<text class=\"participant-label\" x=\"").Append(Fmt(cx)).Append("\" y=\"").Append(Fmt(topY + 46)).Append("\">Actor</text></g>\n");
        }

        private static void AppendArrow(StringBuilder sb, DrawnArrow arrow, double[] centerX)
        {
            string lineClass = arrow.IsIndirect ? "msg-line-indirect" : "msg-line";
            string marker = arrow.IsIndirect ? "url(#arrow-indirect)" : "url(#arrow)";

            sb.Append("    <g class=\"message\"><title>").Append(EscapeXml(arrow.Message)).Append("</title>");

            if (arrow.IsSelfCall)
            {
                double loopRight = Math.Max(arrow.X1, arrow.X2) + SelfCallLoopWidth;
                double y2 = arrow.Y + SelfCallLoopHeight;
                sb.Append("<path class=\"").Append(lineClass).Append("\" d=\"M ")
                  .Append(Fmt(arrow.X1)).Append(' ').Append(Fmt(arrow.Y))
                  .Append(" H ").Append(Fmt(loopRight))
                  .Append(" V ").Append(Fmt(y2))
                  .Append(" H ").Append(Fmt(arrow.X2))
                  .Append("\" marker-end=\"").Append(marker).Append("\"/>");

                string displayMsg = TruncateToWidth(arrow.Message, MaxAutoColumnGap - 20, 12);
                sb.Append("<text class=\"msg-label\" x=\"").Append(Fmt(arrow.X1 + 6))
                  .Append("\" y=\"").Append(Fmt(arrow.Y - 5))
                  .Append("\" text-anchor=\"start\">")
                  .Append(EscapeXml(displayMsg)).Append("</text>");
            }
            else
            {
                sb.Append("<line class=\"").Append(lineClass)
                  .Append("\" x1=\"").Append(Fmt(arrow.X1))
                  .Append("\" y1=\"").Append(Fmt(arrow.Y))
                  .Append("\" x2=\"").Append(Fmt(arrow.X2))
                  .Append("\" y2=\"").Append(Fmt(arrow.Y))
                  .Append("\" marker-end=\"").Append(marker).Append("\"/>");

                double span = Math.Abs(arrow.X2 - arrow.X1);
                double maxTextW = Math.Max(48, span - 16);
                string displayMsg = TruncateToWidth(arrow.Message, maxTextW, 12);
                double midX = (arrow.X1 + arrow.X2) / 2.0;

                sb.Append("<text class=\"msg-label\" x=\"").Append(Fmt(midX))
                  .Append("\" y=\"").Append(Fmt(arrow.Y - 5))
                  .Append("\" text-anchor=\"middle\">")
                  .Append(EscapeXml(displayMsg)).Append("</text>");
            }

            sb.Append("</g>\n");
        }

        private Participant GetOrCreateParticipant(string rawType)
        {
            string key = string.IsNullOrWhiteSpace(rawType) ? string.Empty : rawType.Trim();
            if (_typeToParticipant.TryGetValue(key, out var existing))
            {
                return existing;
            }

            string fullName = string.IsNullOrWhiteSpace(key) ? "Global" : key;
            bool isActor = string.Equals(fullName, "Actor", StringComparison.OrdinalIgnoreCase);

            string shortOrFull = fullName;
            if (!isActor && _simplify)
            {
                int lastDot = fullName.LastIndexOf('.');
                if (lastDot >= 0 && lastDot < fullName.Length - 1)
                {
                    string shortName = fullName.Substring(lastDot + 1);
                    if (_usedShortLabels.Add(shortName))
                    {
                        shortOrFull = shortName;
                    }
                }
            }

            var p = new Participant
            {
                Index = _participants.Count,
                FullName = fullName,
                ShortOrFullLabel = shortOrFull,
                IsActor = isActor
            };

            _typeToParticipant[key] = p;
            _participants.Add(p);
            return p;
        }

        private static double EstimateCharWidth(char c, double scale)
        {
            if (c == 'i' || c == 'l' || c == 'I' || c == '!' || c == '|' || c == '.' || c == ',' || c == ':' || c == ';' || c == '\'' || c == '`')
            {
                return 3.2 * scale;
            }
            if (c == 'f' || c == 'j' || c == 'r' || c == 't' || c == ' ' || c == '(' || c == ')' || c == '[' || c == ']')
            {
                return 4.3 * scale;
            }
            if (c == 'W' || c == 'M' || c == 'm' || c == 'w' || c == 'Q' || c == 'O' || c == 'G' || c == '@')
            {
                return 9.5 * scale;
            }
            return (char.IsUpper(c) ? 7.8 : 6.5) * scale;
        }

        private static double EstimateTextWidth(string text, double fontSize)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            double scale = fontSize / 12.0;
            double total = 0;
            for (int i = 0; i < text.Length; i++)
            {
                total += EstimateCharWidth(text[i], scale);
            }

            return total;
        }

        private static string TruncateToWidth(string text, double maxWidth, double fontSize)
        {
            if (string.IsNullOrEmpty(text) || EstimateTextWidth(text, fontSize) <= maxWidth)
            {
                return text ?? string.Empty;
            }

            double scale = fontSize / 12.0;
            double ellipsisW = 9.0 * scale;
            double budget = Math.Max(16, maxWidth - ellipsisW);
            double acc = 0;
            int len = 0;

            while (len < text.Length)
            {
                double cw = EstimateCharWidth(text[len], scale);
                if (acc + cw > budget)
                {
                    break;
                }
                acc += cw;
                len++;
            }

            return len > 0 ? text.Substring(0, len) + "…" : "…";
        }

        private static string EscapeXml(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(value.Length + 8);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\'': sb.Append("&apos;"); break;
                    case '\r':
                    case '\n':
                    case '\t':
                        sb.Append(' ');
                        break;
                    default:
                        if (!char.IsControl(c))
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }

            return sb.ToString();
        }

        private static string Fmt(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

        private enum OpKind
        {
            Call,
            Activate,
            Deactivate,
            Create
        }

        private sealed class Op
        {
            public OpKind Kind;
            public int SourceIndex;
            public int TargetIndex;
            public string Message;
            public bool IsIndirect;
        }

        private sealed class Participant
        {
            public int Index;
            public string FullName;
            public string ShortOrFullLabel;
            public string DisplayLabel;
            public bool IsActor;
            public bool IsDynamic;
            public double BoxWidth;
            public double CreatedBoxTopY;
            public double LifelineStartY;
        }

        private sealed class ActiveBar
        {
            public int ParticipantIndex;
            public int Depth;
            public double StartY;
            public double EndY;
        }

        private sealed class DrawnArrow
        {
            public int SourceIndex;
            public int TargetIndex;
            public double X1;
            public double X2;
            public double Y;
            public string Message;
            public bool IsIndirect;
            public bool IsSelfCall;
        }
    }
}
