using System;
using System.Collections.Generic;
using System.Linq;

namespace T3LabRevit.Core
{
    /// <summary>
    /// Where each agent's cursor label goes on screen, and how long it is: the zoomed-out and many-agents rules of Agent
    /// Cursors (docs/agent-cursors-ui.md §8). Pure: screen px in, screen px out, no UI, no host API; the same file in T3Lab
    /// Revit MCP and T3Lab CAD MCP (other namespace), the same rules in t3style.rb (SketchUp) and t3lab_agent_bar.py
    /// (cursor_layout, tested by tests/test_cursor_layout.py in all five MCPs).
    ///   1. Length by zoom: the element worked on is ≥ FullLabelMinPx on screen → name + caption; ≥ NameLabelMinPx → name;
    ///      smaller → the initial. Unknown size (TargetPx &lt; 0) → full.
    ///   2. Groups: tips closer than ClusterPx (to the group's first, by slot) are one group; its darts fan out FanPx apart.
    ///      A group of 2..StackMax whose labels are all full stacks them; any other group shows one chip "3 agents".
    ///   3. No overlap: labels, stacks and chips are placed by slot (an agent keeps its place when another comes); each tries
    ///      right-below, right-above, left-below, left-above of its tip, inside the view; a label that fits nowhere gets one
    ///      step shorter (full → name → initial) and tries again; an initial or a chip that still fits nowhere takes the nearest
    ///      free row up to ForceRows rows further down or up, else right-below.
    /// </summary>
    internal static class CursorLayout
    {
        internal enum Level { Full = 0, Name = 1, Initial = 2 }

        internal sealed class Item
        {
            public string Key;
            /// <summary>Stable per agent (the order it came in): the lower slot is placed first and keeps its place.</summary>
            public int Slot;
            /// <summary>The dart's tip, screen px.</summary>
            public double X, Y;
            /// <summary>Size on screen (px, the larger side) of what it works on; below 0 = unknown.</summary>
            public double TargetPx = -1;
            /// <summary>Label widths (px) for each level, measured by the host; the height is T3Style.LabelH.</summary>
            public double FullW, NameW, InitialW = T3Style.LabelH;

            // results
            public Level Level;
            /// <summary>Hidden in a group chip: draw the dart only.</summary>
            public bool InChip;
            public int Group = -1;
            /// <summary>Where the dart is drawn: tip + (DartDx, DartDy).</summary>
            public double DartDx, DartDy;
            /// <summary>The label's top-left corner (screen px) and width.</summary>
            public double LabelX, LabelY, LabelW;

            public double WidthAt(Level l) => l == Level.Full ? FullW : l == Level.Name ? NameW : InitialW;
        }

        internal sealed class Chip
        {
            public double X, Y, W;
            public string Text;
            public readonly List<string> Keys = new List<string>();
        }

        public static Level LevelFor(double targetPx) =>
            targetPx < 0 || targetPx >= T3Style.FullLabelMinPx ? Level.Full : targetPx >= T3Style.NameLabelMinPx ? Level.Name : Level.Initial;

        struct Box
        {
            public double L, T, R, B;
            public bool Hits(Box o) => L < o.R && o.L < R && T < o.B && o.T < B;
        }

        /// <summary>Lays out every cursor's label (results on the items) and returns the group chips. chipWidth measures a
        /// chip's text ("3 agents") in px; viewW / viewH ≤ 0 = no edge to keep inside.</summary>
        public static List<Chip> Arrange(IList<Item> items, double viewW, double viewH, Func<string, double> chipWidth)
        {
            var chips = new List<Chip>();
            List<Item> ordered = items.OrderBy(i => i.Slot).ThenBy(i => i.Key, StringComparer.Ordinal).ToList();
            foreach (Item it in ordered)
            {
                it.Level = LevelFor(it.TargetPx);
                it.InChip = false;
                it.Group = -1;
                it.DartDx = it.DartDy = 0;
            }

            // groups: by slot, each joins the first group whose first tip is near
            var groups = new List<List<Item>>();
            foreach (Item it in ordered)
            {
                List<Item> g = groups.FirstOrDefault(x => Dist(x[0], it) < T3Style.ClusterPx);
                if (g == null) groups.Add(g = new List<Item>());
                it.Group = groups.IndexOf(g);
                g.Add(it);
            }

            var placed = new List<Box>();
            foreach (List<Item> g in groups)
            {
                Item a = g[0];
                if (g.Count > 1)
                    for (int i = 0; i < g.Count; i++)
                    {
                        g[i].DartDx = a.X + i * T3Style.FanPx - g[i].X;
                        g[i].DartDy = a.Y - g[i].Y;
                    }
                double fan = (g.Count - 1) * T3Style.FanPx;
                if (g.Count == 1)
                {
                    PlaceLabel(a, viewW, viewH, placed);
                    continue;
                }
                if (g.Count <= T3Style.StackMax && g.All(x => x.Level == Level.Full) && PlaceStack(g, fan, viewW, viewH, placed)) continue;
                // a bigger group, or one with short labels, or a stack that fits nowhere: one chip
                var chip = new Chip { Text = T3Style.GroupText(g.Count) };
                chip.W = Math.Ceiling(chipWidth(chip.Text) + 2 * T3Style.LabelPadX + g.Count * (T3Style.StateDot + 2));
                foreach (Item it in g)
                {
                    it.InChip = true;
                    chip.Keys.Add(it.Key);
                }
                Box b = Place(a.X + fan, a.Y, chip.W, T3Style.LabelH, viewW, viewH, placed, true).Value;
                chip.X = b.L;
                chip.Y = b.T;
                placed.Add(b);
                chips.Add(chip);
            }
            return chips;
        }

        static double Dist(Item a, Item b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        static void PlaceLabel(Item it, double viewW, double viewH, List<Box> placed)
        {
            for (Level l = it.Level; ; l++)
            {
                bool last = l == Level.Initial;
                Box? b = Place(it.X + it.DartDx, it.Y + it.DartDy, it.WidthAt(l), T3Style.LabelH, viewW, viewH, placed, last);
                if (b == null) continue;
                it.Level = l;
                it.LabelX = b.Value.L;
                it.LabelY = b.Value.T;
                it.LabelW = it.WidthAt(l);
                placed.Add(b.Value);
                return;
            }
        }

        /// <summary>Full labels one under the other beside the fanned darts; false when the block fits nowhere.</summary>
        static bool PlaceStack(List<Item> g, double fan, double viewW, double viewH, List<Box> placed)
        {
            double w = g.Max(x => x.FullW), h = g.Count * T3Style.LabelH + (g.Count - 1) * T3Style.StackGap;
            Box? b = Place(g[0].X + fan, g[0].Y, w, h, viewW, viewH, placed, false);
            if (b == null) return false;
            for (int i = 0; i < g.Count; i++)
            {
                g[i].Level = Level.Full;
                g[i].LabelX = b.Value.L;
                g[i].LabelY = b.Value.T + i * (T3Style.LabelH + T3Style.StackGap);
                g[i].LabelW = g[i].FullW;
            }
            placed.Add(b.Value);
            return true;
        }

        /// <summary>The first of right-below, right-above, left-below, left-above of the tip that is free and inside the view;
        /// null when none is (or right-below when force).</summary>
        static Box? Place(double x, double y, double w, double h, double viewW, double viewH, List<Box> placed, bool force)
        {
            double right = x + T3Style.LabelDx, left = x - T3Style.LabelGap - w, below = y + T3Style.LabelDy, above = y - T3Style.LabelGap - h;
            double[][] spots = { new[] { right, below }, new[] { right, above }, new[] { left, below }, new[] { left, above } };
            foreach (double[] s in spots)
            {
                var b = new Box { L = s[0], T = s[1], R = s[0] + w, B = s[1] + h };
                bool inside = viewW <= 0 || viewH <= 0 || (b.L >= 0 && b.T >= 0 && b.R <= viewW && b.B <= viewH);
                if (inside && !placed.Any(p => p.Hits(b))) return b;
            }
            if (!force) return null;
            // nothing short fits beside the tip: the nearest free row further down or up, else right-below
            for (int k = 1; k <= T3Style.ForceRows; k++)
            {
                double step = k * (h + T3Style.StackGap);
                double[][] more = { new[] { right, below + step }, new[] { right, above - step }, new[] { left, below + step }, new[] { left, above - step } };
                foreach (double[] s in more)
                {
                    var b = new Box { L = s[0], T = s[1], R = s[0] + w, B = s[1] + h };
                    bool inside = viewW <= 0 || viewH <= 0 || (b.L >= 0 && b.T >= 0 && b.R <= viewW && b.B <= viewH);
                    if (inside && !placed.Any(p => p.Hits(b))) return b;
                }
            }
            return new Box { L = right, T = below, R = right + w, B = below + h };
        }
    }
}
