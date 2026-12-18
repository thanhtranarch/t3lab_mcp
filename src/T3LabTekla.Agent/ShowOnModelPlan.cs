using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace T3LabTekla.Agent
{
    /// <summary>
    /// Show on model, the part with no Tekla API (tests/preview_test runs it): what an AI step shows on the model and in which
    /// colour. Agent Cursors for Tekla (docs/agent-cursors-ui.md §8): Tekla has no overlay the agent can draw a cursor on, so a
    /// step that created or changed objects colours them for a moment instead (ShowOnModel.cs).
    /// </summary>
    internal static class ShowOnModelPlan
    {
        /// <summary>Seconds the colour stays (T3Style.BoxHoldS).</summary>
        public const double HoldS = 3.5;
        /// <summary>More objects than this: the first Max.</summary>
        public const int Max = 500;
        /// <summary>The file in the data folder that turns it off (the switch on the T3Lab Agent Bar).</summary>
        public const string OffFile = "show_on_model.off";
        /// <summary>T3 Lattice create green / modify blue as 0..1 RGB (Tekla's Color).</summary>
        public static readonly double[] Create = { 46 / 255.0, 154 / 255.0, 65 / 255.0 }, Modify = { 37 / 255.0, 99 / 255.0, 235 / 255.0 };

        /// <summary>create / modify for a Write tool that leaves objects to show; null for delete, macros and the rest.</summary>
        public static string ActionOf(string tool)
        {
            string t = (tool ?? "").ToLowerInvariant();
            if (t.Contains("delete") || t.Contains("macro") || t.Contains("narrate") || t.Contains("cursor") || t.Contains("save")) return null;
            if (t.StartsWith("create_", StringComparison.Ordinal) || t.StartsWith("copy_", StringComparison.Ordinal)) return "create";
            return "modify";
        }

        /// <summary>
        /// The object ids a step's result names: an info row ({"id": n}), "created" (ids or rows) and "objects" (rows), in
        /// order, once each; else the ids the call was given (move, set_user_properties, set_phase answer with counts).
        /// </summary>
        public static List<int> Ids(object value, IEnumerable<int> argIds)
        {
            var found = new List<int>();
            Walk(value, found, 0);
            if (found.Count == 0 && argIds != null) found.AddRange(argIds);
            return found.Distinct().Take(Max).ToList();
        }

        static void Walk(object v, List<int> found, int depth)
        {
            if (v == null || depth > 3) return;
            if (v is IDictionary<string, object> d)
            {
                if (d.TryGetValue("id", out object id) && AsId(id) is int n) found.Add(n);
                foreach (string key in new[] { "created", "objects" })
                    if (d.TryGetValue(key, out object list) && list is IEnumerable items && !(list is string))
                        foreach (object item in items)
                        {
                            if (AsId(item) is int m) found.Add(m);
                            else Walk(item, found, depth + 1);
                        }
            }
        }

        static int? AsId(object o)
        {
            switch (o)
            {
                case int i: return i > 0 ? i : (int?)null;
                case long l when l > 0 && l <= int.MaxValue: return (int)l;
                default: return null;
            }
        }
    }
}
