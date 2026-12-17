using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Task = System.Threading.Tasks.Task;
using Tekla.Structures.Geometry3d;
using Tekla.Structures.Model;
using Tekla.Structures.Model.UI;

namespace T3LabTekla.Agent
{
    /// <summary>
    /// Show on model (Agent Cursors for Tekla, docs/agent-cursors-ui.md §8). After a Write tool committed, the objects it
    /// created or changed take the action colour (ModelObjectVisualization.SetTemporaryState: no model change, no undo step) and
    /// a short label "Agent · Created 2" is drawn at the first one (GraphicsDrawer, temporary graphics); after
    /// ShowOnModelPlan.HoldS the colours clear. Off while show_on_model.off exists in the data folder. Never fails the step.
    /// </summary>
    internal static class ShowOnModel
    {
        static int _gen;

        static string OffPath => Path.Combine(Log.DataDir, ShowOnModelPlan.OffFile);

        public static void Show(Model model, ToolDef def, Args args, object value, string agent)
        {
            try
            {
                string action = def.Kind == ToolKind.Write ? ShowOnModelPlan.ActionOf(def.Name) : null;
                if (action == null || File.Exists(OffPath)) return;
                List<int> ids = ShowOnModelPlan.Ids(value, SafeIds(args));
                if (ids.Count == 0) return;
                var objects = new List<ModelObject>();
                foreach (int id in ids)
                {
                    ModelObject o = model.SelectModelObject(new Tekla.Structures.Identifier(id));
                    if (o != null) objects.Add(o);
                }
                if (objects.Count == 0) return;
                double[] c = action == "create" ? ShowOnModelPlan.Create : ShowOnModelPlan.Modify;
                var color = new Color(c[0], c[1], c[2]);
                ModelObjectVisualization.SetTemporaryState(objects, color);
                Point at = LabelPoint(objects[0]);
                if (at != null)
                    new GraphicsDrawer().DrawText(at, (string.IsNullOrEmpty(agent) ? "AI" : agent) + " · " +
                        (action == "create" ? "Created " : "Changed ") + objects.Count, color);
                int gen = Interlocked.Increment(ref _gen);
                Task.Delay(TimeSpan.FromSeconds(ShowOnModelPlan.HoldS)).ContinueWith(_ => Clear(gen, 0));
            }
            catch (Exception ex)
            {
                Log.Info("show on model: " + ex.Message);
            }
        }

        static IEnumerable<int> SafeIds(Args args)
        {
            try { return args.Ids(); }
            catch (Exception) { return null; }
        }

        /// <summary>The top centre of the object's box, where the label goes; null when it has none.</summary>
        static Point LabelPoint(ModelObject o)
        {
            try
            {
                if (o is Part part)
                {
                    Solid s = part.GetSolid();
                    return new Point((s.MinimumPoint.X + s.MaximumPoint.X) / 2, (s.MinimumPoint.Y + s.MaximumPoint.Y) / 2, s.MaximumPoint.Z);
                }
                return o.GetCoordinateSystem()?.Origin;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Clears the colours, in the Tekla slot so it never runs inside another call; a newer Show wins.</summary>
        static void Clear(int gen, int tries)
        {
            if (gen != Volatile.Read(ref _gen)) return;
            try
            {
                using (Entry.Queue.Enter("t3lab", "show_on_model", "auto", 1000))
                {
                    if (gen != Volatile.Read(ref _gen)) return;
                    ModelObjectVisualization.ClearAllTemporaryStates();
                }
            }
            catch (Conductor.BusyException)
            {
                if (tries < 5) Task.Delay(2000).ContinueWith(_ => Clear(gen, tries + 1));
            }
            catch (Exception ex)
            {
                Log.Info("show on model, clear: " + ex.Message);
            }
        }
    }
}
