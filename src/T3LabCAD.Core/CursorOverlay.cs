using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Polyline = Autodesk.AutoCAD.DatabaseServices.Polyline;
using AcColor = Autodesk.AutoCAD.Colors.Color;
using SysColor = System.Drawing.Color;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using CursorState = T3LabCAD.Core.T3Style.CursorState;

namespace T3LabCAD.Core
{
    /// <summary>
    /// Agent Cursors on the drawing (docs/agent-cursors-ui.md §8): AutoCAD transient graphics (never saved in the DWG, not
    /// undoable, no layer). Per AI app one solid dart in its role colour and one label pill inverse to the drawing's
    /// background (an MText with a background fill: rectangular, one weight; the state is a coloured square at its left), that
    /// glides to the work and draws along the lines, polylines and arcs a call created; frames round what it touched (green
    /// created, blue changed, red dashed deleted) whose stroke thickens once. Transients have no transparency, so there is no
    /// fill under a frame and an idle cursor goes muted instead of fading. Everything is sized in screen pixels × drawing units
    /// per pixel and rebuilt when the user zooms (VIEWSIZE / SCREENSIZE checked on the timer while something is on screen),
    /// so it keeps its size; zoomed out, labels shorten and agents close together group (CursorLayout, the same rules as
    /// Revit and SketchUp). Offsets assume a plan view (no view twist). The timer runs at 30 ms while something moves, 250 ms
    /// while cursors only wait, and stops when nothing is left. Main thread only.
    /// TransientManager.CurrentTransientManager follows the active drawing, so everything is erased before that drawing stops
    /// being active (DocumentToBeDeactivated / ToBeDestroyed). A transient that could not be erased is never disposed (the
    /// drawing may still draw it): it is kept alive instead.
    /// </summary>
    internal sealed class CursorOverlay : IDisposable
    {
        const string Host = "AutoCAD";
        const int MaxBoxes = 12, MaxPath = 8, MaxPathPoints = 40, BoxLabelsMax = 4, MaxDashes = 240;
        const double ReplayStepMs = 900;
        /// <summary>MText: text height (cap height) of an 11 px label, the background's margin, a character's width (estimate).</summary>
        const double TextPx = 8, CharPx = 6.2;

        static readonly IntegerCollection AllViewports = new IntegerCollection();
        static readonly List<Entity> Orphans = new List<Entity>();

        sealed class Leg
        {
            public Point3d From, To;
            public double Ms;
            public bool Draw;        // straight, with a line growing behind the tip
        }

        sealed class Pointer
        {
            public readonly List<Entity> Parts = new List<Entity>();
            public readonly Queue<Leg> Legs = new Queue<Leg>();
            public Leg Leg;
            public Line Trail;
            public Point3d At, Goal;            // the tip now, and where its legs end
            public DateTime LegStart, Seen, Since;
            public int Slot;
            public double TargetSize = -1;      // drawing units: the size of what it points at (-1 = nothing)
            public SysColor Color;              // role (Paper value)
            public string Agent, Text = "", Built;
            public CursorState State = CursorState.Idle;
            public bool Faded, PulseOnArrive;
            public CursorLayout.Item Place;     // the last layout (offsets in px from the tip)
        }

        sealed class Pulse
        {
            public Circle Ring;
            public DateTime Start;
            public double FromPx, ToPx;
        }

        sealed class Glow
        {
            public Polyline Frame;
            public DateTime Start;
        }

        readonly List<Entity> _boxes = new List<Entity>(), _chips = new List<Entity>();
        readonly List<Pulse> _pulses = new List<Pulse>();
        readonly List<Glow> _glows = new List<Glow>();
        readonly Dictionary<string, Pointer> _pointers = new Dictionary<string, Pointer>();
        readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = 30 };
        readonly Queue<Tuple<string, SysColor, AgentStep, List<ObjectId>>> _replay = new Queue<Tuple<string, SysColor, AgentStep, List<ObjectId>>>();
        DateTime _boxesUntil, _nextReplay;
        Document _doc;
        ObjectId _textStyle; // text in transients needs a style of the drawing
        double _upp = 1, _viewW, _viewH;    // drawing units per screen pixel, the view in px
        bool _dark = true;
        int _nextSlot;

        public CursorOverlay()
        {
            _timer.Tick += (s, e) =>
            {
                try { Tick(); }
                catch (Exception ex) { Log.Error("agent cursors tick: " + ex.Message); Clear(); }
            };
            AcApp.DocumentManager.DocumentToBeDeactivated += OnLeaving;
            AcApp.DocumentManager.DocumentToBeDestroyed += OnLeaving;
        }

        /// <summary>Still the active drawing: its transient manager is the current one.</summary>
        void OnLeaving(object sender, DocumentCollectionEventArgs e)
        {
            try
            {
                if (_doc != null && e.Document == _doc) Clear();
            }
            catch (Exception ex) { Log.Error("agent cursors leave: " + ex.Message); }
        }

        bool OnActiveDocument() => _doc != null && AcApp.DocumentManager.MdiActiveDocument == _doc;

        static TransientManager Tm => TransientManager.CurrentTransientManager;

        static AcColor ToAcad(uint argb) => AcColor.FromRgb((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

        static uint Argb(SysColor c) => 0xFF000000u | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

        /// <summary>A Paper colour as drawn on this drawing's background (night values on a dark one).</summary>
        AcColor Ink(uint paper) => ToAcad(T3Style.OnCanvas(paper, _dark));

        /// <summary>An idle cursor: its colour mixed 55 % into the background (no transparency in transients).</summary>
        AcColor Muted(uint paper)
        {
            uint c = T3Style.OnCanvas(paper, _dark), bg = _dark ? 0xFF212830u : 0xFFFFFFFFu;
            byte Mix(int shift) => (byte)Math.Round(((c >> shift) & 0xFF) * 0.45 + ((bg >> shift) & 0xFF) * 0.55);
            return AcColor.FromRgb(Mix(16), Mix(8), Mix(0));
        }

        /// <summary>The nearest AutoCAD colour index, for a colour inside an MText (\C).</summary>
        static int Aci(uint argb) => EntityColor.LookUpAci((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

        /// <summary>The view: drawing units per screen pixel and the view's size in pixels (VIEWSIZE, SCREENSIZE).</summary>
        static bool Measure(out double upp, out double w, out double h)
        {
            upp = 1; w = 0; h = 0;
            try
            {
                double viewSize = Convert.ToDouble(AcApp.GetSystemVariable("VIEWSIZE"), CultureInfo.InvariantCulture);
                object size = AcApp.GetSystemVariable("SCREENSIZE");
                if (size is Point2d s && s.Y > 1) { w = s.X; h = s.Y; }
                else { w = 1200; h = 800; }
                upp = Math.Max(viewSize, 1e-9) / h;
                return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>The drawing's background is dark: model space (TILEMODE 1) or a layout, from AutoCAD's display options;
        /// model space is dark and a layout light when they cannot be read.</summary>
        static bool DarkBackground()
        {
            bool model = true;
            try { model = Convert.ToInt32(AcApp.GetSystemVariable("TILEMODE"), CultureInfo.InvariantCulture) == 1; } catch (Exception) { }
            try
            {
                dynamic display = ((dynamic)AcApp.Preferences).Display;
                long ole = Convert.ToInt64(model ? display.GraphicsWinModelBackgrndColor : display.GraphicsWinLayoutBackgrndColor, CultureInfo.InvariantCulture) & 0xFFFFFF;
                double r = ole & 0xFF, g = (ole >> 8) & 0xFF, b = (ole >> 16) & 0xFF;   // OLE_COLOR: 0x00BBGGRR
                return 0.2126 * r + 0.7152 * g + 0.0722 * b < 128;
            }
            catch (Exception) { return model; }
        }

        /// <summary>World → screen px (plan view: the view's centre and VIEWSIZE; no twist).</summary>
        Point2d ToScreen(Point3d p)
        {
            try
            {
                using (ViewTableRecord v = _doc.Editor.GetCurrentView())
                {
                    Matrix3d toDcs = (Matrix3d.Rotation(-v.ViewTwist, v.ViewDirection, v.Target)
                        * Matrix3d.Displacement(v.Target - Point3d.Origin) * Matrix3d.PlaneToWorld(v.ViewDirection)).Inverse();
                    Point3d d = p.TransformBy(toDcs);
                    return new Point2d((d.X - v.CenterPoint.X) / _upp + _viewW / 2, _viewH / 2 - (d.Y - v.CenterPoint.Y) / _upp);
                }
            }
            catch (Exception) { return new Point2d(_viewW / 2, _viewH / 2); }
        }

        /// <summary>A point dx px right and dy px down of p (screen axes = world X / -Y in a plan view).</summary>
        Point3d Px(Point3d p, double dx, double dy) => new Point3d(p.X + dx * _upp, p.Y - dy * _upp, p.Z);

        void Add(Entity e, List<Entity> into)
        {
            Tm.AddTransient(e, TransientDrawingMode.DirectTopmost, 128, AllViewports);
            into.Add(e);
        }

        void Erase(List<Entity> items)
        {
            bool current = OnActiveDocument();
            foreach (Entity e in items)
            {
                bool erased = false;
                if (current)
                {
                    try { erased = Tm.EraseTransient(e, AllViewports); }
                    catch (Exception) { /* not shown any more */ }
                }
                if (erased) e.Dispose();
                else Orphans.Add(e); // maybe still drawn by another drawing: never free it
            }
            items.Clear();
        }

        void ClearBoxes()
        {
            foreach (Pointer p in _pointers.Values) p.Trail = null;   // trails live in _boxes
            _glows.Clear();
            Erase(_boxes);
        }

        public void Clear()
        {
            _replay.Clear();
            ClearBoxes();
            Erase(_pulses.Select(x => (Entity)x.Ring).ToList());
            _pulses.Clear();
            Erase(_chips);
            foreach (Pointer p in _pointers.Values) Erase(p.Parts);
            _pointers.Clear();
            _timer.Stop();
        }

        public void Dispose()
        {
            Clear();
            _doc = null;
            try
            {
                AcApp.DocumentManager.DocumentToBeDeactivated -= OnLeaving;
                AcApp.DocumentManager.DocumentToBeDestroyed -= OnLeaving;
            }
            catch (Exception) { /* AutoCAD is closing */ }
            _timer.Dispose();
        }

        // ---------------------------------------------------------------- one step

        /// <summary>One step: frames round its targets (frames=false: only the pointer moves, for reads and view changes).</summary>
        public void Show(Document doc, string agent, SysColor color, AgentStep step, List<ObjectId> targets, bool frames)
        {
            if (_doc != doc) Clear();
            _doc = doc;
            if (!OnActiveDocument()) return;
            ClearBoxes();
            Measure(out _upp, out _viewW, out _viewH);
            bool dark = DarkBackground();
            if (dark != _dark) { _dark = dark; foreach (Pointer q in _pointers.Values) q.Built = null; }
            var boxes = new List<Tuple<Extents3d, string, string>>();   // bounds, action (Create / Modify / Read), subject
            var created = new HashSet<string>(step.Created, StringComparer.OrdinalIgnoreCase); // main thread, like every writer
            string touch = step.Action == ActionKind.Read || step.Action == ActionKind.View ? "Read" : "Modify";
            var union = new Extents3d();
            bool any = false;
            var subjects = new List<string>();
            var kinds = new HashSet<string>();
            var path = new List<List<Point3d>>();
            _textStyle = doc.Database.Textstyle;
            using (Transaction tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (ObjectId id in targets)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Entity ent)) continue;
                    Extents3d? b;
                    try { b = ent.Bounds; } catch (Exception) { continue; }
                    if (!b.HasValue) continue;
                    if (any) union.AddExtents(b.Value); else union = b.Value;
                    any = true;
                    kinds.Add(Kind(ent));
                    bool isNew = created.Contains(id.Handle.ToString());
                    if (subjects.Count < 2) subjects.Add(Subject(ent, tr));
                    if (boxes.Count < MaxBoxes)
                        boxes.Add(Tuple.Create(b.Value, isNew ? "Create" : touch, Subject(ent, tr) + " · " + ent.Layer));
                    if (frames && isNew && step.Action == ActionKind.Create && path.Count < MaxPath)
                    {
                        List<Point3d> pts = PathOf(ent);
                        if (pts != null) path.Add(pts);
                    }
                }
                tr.Commit();
            }
            double hold = T3Style.BoxHoldS;
            if (frames)
            {
                int labelled = 0;
                foreach (var b in boxes) Frame(b.Item1, b.Item2, b.Item3, labelled++ < BoxLabelsMax);
                if (targets.Count > MaxBoxes && any) Frame(union, touch, $"{targets.Count} items", true);
                foreach (Extents3d gone in step.ErasedBoxes.Take(MaxBoxes)) Frame(gone, "Delete", null, labelled++ < BoxLabelsMax);
            }

            // the label says what was made when it is one thing or one kind: "Line 3450", "Circle ×4"
            string subject = !frames || subjects.Count == 0 ? null : subjects.Count == 1 ? subjects[0] : kinds.Count == 1 ? kinds.First() + " ×" + targets.Count : null;
            Extents3d? first = boxes.Count > 0 ? boxes[0].Item1 : frames && step.ErasedBoxes.Count > 0 ? step.ErasedBoxes[0] : (Extents3d?)null;
            Pointer p = PointerFor(agent, color, first.HasValue, first.HasValue ? Centre(first.Value) : (Point3d?)null);
            if (p != null)
            {
                SetText(p, step.State == StepState.Ok ? CursorState.Done : CursorState.Failed, subject ?? step.Caption);
                if (first.HasValue) p.TargetSize = Math.Max(first.Value.MaxPoint.X - first.Value.MinPoint.X, first.Value.MaxPoint.Y - first.Value.MinPoint.Y);
                double travel;
                if (path.Count > 0) travel = DrawAlong(p, path);
                else
                {
                    Extents3d? last = boxes.Count > 0 ? boxes[boxes.Count - 1].Item1 : first;
                    travel = last.HasValue ? GlideTo(p, Centre(last.Value)) : 0;
                }
                hold += travel / 1000.0;
                p.PulseOnArrive = true;   // the "click" where it lands
                if (travel <= 0) { AddPulse(p.Goal, p.Color); p.PulseOnArrive = false; }
            }
            Relayout();
            _boxesUntil = DateTime.Now.AddSeconds(hold);
            Run();
        }

        static Point3d Centre(Extents3d b) => new Point3d((b.MinPoint.X + b.MaxPoint.X) / 2, (b.MinPoint.Y + b.MaxPoint.Y) / 2, 0);

        /// <summary>A frame round what a step touched: BoxStroke px wide (dashed when deleted), padded BoxPad px; its label pill
        /// above it while the frame is big enough on screen.</summary>
        void Frame(Extents3d b, string action, string subject, bool withLabel)
        {
            double pad = T3Style.BoxPad * _upp;
            Point3d min = b.MinPoint, max = b.MaxPoint;
            AcColor ink = Ink(T3Style.Action(action));
            var corners = new[]
            {
                new Point2d(min.X - pad, min.Y - pad), new Point2d(max.X + pad, min.Y - pad),
                new Point2d(max.X + pad, max.Y + pad), new Point2d(min.X - pad, max.Y + pad),
            };
            double width = T3Style.BoxStroke * _upp;
            if (action == "Delete") Dashes(corners, ink, width);
            else
            {
                var rect = new Polyline();
                for (int i = 0; i < 4; i++) rect.AddVertexAt(i, corners[i], 0, 0, 0);
                rect.Closed = true;
                rect.ConstantWidth = width;
                rect.Color = ink;
                Add(rect, _boxes);
                _glows.Add(new Glow { Frame = rect, Start = DateTime.Now.AddMilliseconds(T3Style.GlideMs * 0.6) });
            }
            double sizePx = Math.Max(max.X - min.X, max.Y - min.Y) / _upp;
            if (!withLabel || sizePx < T3Style.NameLabelMinPx) return;
            Point3d topLeft = new Point3d(min.X - pad, max.Y + pad, 0);
            AddPill(_boxes, Px(topLeft, 0, -T3Style.LabelH - 3), T3Style.BoxCaption(action, subject), null, new[] { T3Style.Action(action) });
        }

        /// <summary>A dashed rectangle (DeleteDash px): short wide polylines, at most MaxDashes, else one solid outline.</summary>
        void Dashes(Point2d[] corners, AcColor ink, double width)
        {
            double on = T3Style.DeleteDash[0] * _upp, off = T3Style.DeleteDash[1] * _upp;
            double perimeter = 0;
            for (int i = 0; i < 4; i++) perimeter += corners[i].GetDistanceTo(corners[(i + 1) % 4]);
            if (perimeter / (on + off) > MaxDashes) { on = perimeter / MaxDashes * on / (on + off); off = perimeter / MaxDashes - on; }
            for (int i = 0; i < 4; i++)
            {
                Point2d a = corners[i], b = corners[(i + 1) % 4];
                double len = a.GetDistanceTo(b);
                Vector2d dir = len > 0 ? (b - a) * (1.0 / len) : new Vector2d();
                for (double t = 0; t < len; t += on + off)
                {
                    var dash = new Polyline();
                    dash.AddVertexAt(0, a + dir * t, 0, 0, 0);
                    dash.AddVertexAt(1, a + dir * Math.Min(len, t + on), 0, 0, 0);
                    dash.ConstantWidth = width;
                    dash.Color = ink;
                    Add(dash, _boxes);
                }
            }
        }

        /// <summary>
        /// A label pill with its top-left corner at topLeft: an MText with a background fill in the pill colour (inverse to the
        /// drawing's background), text in the pill's text colour, an optional caption in the caption colour (an MText colour
        /// code, the nearest AutoCAD colour index) and a StateDot px square per colour in dots at its left (a cursor's state,
        /// a group chip's agents). Room for the squares is made with non-breaking spaces, so it depends a little on the
        /// drawing's text style.
        /// </summary>
        void AddPill(List<Entity> into, Point3d topLeft, string name, string caption, IList<uint> dots)
        {
            double margin = (T3Style.LabelH - TextPx) / 2;              // the background's margin round the text (all sides)
            int n = dots?.Count ?? 0;
            double room = n == 0 ? 0 : n * (T3Style.StateDot + 2) + 2;
            string lead = n == 0 ? "" : string.Concat(Enumerable.Repeat("\\~", (int)Math.Ceiling(room / 3.0))) + " ";
            string text = Escape(name) + (string.IsNullOrEmpty(caption) ? "" : "  {\\C" + Aci(T3Style.PillCaption(_dark)) + ";" + Escape(caption) + "}");
            var m = new MText
            {
                TextStyleId = _textStyle,
                TextHeight = TextPx * _upp,
                Location = Px(topLeft, margin, T3Style.LabelH / 2),
                Attachment = AttachmentPoint.MiddleLeft,
                Color = ToAcad(T3Style.PillText(_dark)),
                BackgroundFill = true,
                UseBackgroundColor = false,
                BackgroundFillColor = ToAcad(T3Style.PillBg(_dark)),
                BackgroundScaleFactor = T3Style.LabelH / TextPx,
                Contents = lead + text,
            };
            Add(m, into);
            double s = T3Style.StateDot, x = margin + 1, y = (T3Style.LabelH - s) / 2;
            for (int i = 0; i < n; i++, x += s + 2)
                Add(new Solid(Px(topLeft, x, y), Px(topLeft, x + s, y), Px(topLeft, x, y + s), Px(topLeft, x + s, y + s)) { Color = Ink(dots[i]) }, into);
        }

        /// <summary>A pill's width in px, estimated (CharPx per character), as CursorLayout needs it.</summary>
        static double Width(string name, string caption, int dots) =>
            Math.Ceiling(((name ?? "").Length + (string.IsNullOrEmpty(caption) ? 0 : caption.Length + 2)) * CharPx + 2 * T3Style.LabelPadX
                + (dots == 0 ? 0 : dots * (T3Style.StateDot + 2) + 4));

        static string Escape(string s) => (s ?? "").Replace("\\", "\\\\").Replace("{", "\\{").Replace("}", "\\}").Replace("\n", " ");

        /// <summary>The press: a ring in the role colour that grows from PulseFromPx to PulseToPx (no fade: transients are opaque).</summary>
        void AddPulse(Point3d at, SysColor role)
        {
            var ring = new Circle(at, Vector3d.ZAxis, T3Style.PulseFromPx * _upp) { Color = Ink(Argb(role)) };
            Add(ring, new List<Entity>());
            _pulses.Add(new Pulse { Ring = ring, Start = DateTime.Now, FromPx = T3Style.PulseFromPx, ToPx = T3Style.PulseToPx });
        }

        // ---------------------------------------------------------------- what an entity is

        static string Kind(Entity e)
        {
            switch (e)
            {
                case Line _: return "Line";
                case Polyline _: return "Polyline";
                case Circle _: return "Circle";
                case Arc _: return "Arc";
                case BlockReference _: return "Block";
                case DBText _:
                case MText _: return "Text";
                case Dimension _: return "Dimension";
                case Hatch _: return "Hatch";
                default:
                    string dxf = e.GetRXClass().DxfName ?? e.GetType().Name;
                    return dxf.Length == 0 ? e.GetType().Name : char.ToUpperInvariant(dxf[0]) + dxf.Substring(1).ToLowerInvariant();
            }
        }

        /// <summary>"Line 3450", "Circle Ø1000", "Block Door-900", "Text "LEVEL 2"", "Dimension 320" (drawing units).</summary>
        static string Subject(Entity e, Transaction tr)
        {
            try
            {
                switch (e)
                {
                    case Line l: return "Line " + Num(l.Length);
                    case Polyline pl: return "Polyline " + Num(pl.Length);
                    case Circle c: return "Circle Ø" + Num(c.Radius * 2);
                    case Arc a: return "Arc R" + Num(a.Radius);
                    case BlockReference br:
                        ObjectId def = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
                        return "Block " + ((tr.GetObject(def, OpenMode.ForRead) as BlockTableRecord)?.Name ?? br.Name);
                    case DBText t: return "Text \"" + Clip(t.TextString) + "\"";
                    case MText m: return "Text \"" + Clip(m.Text) + "\"";
                    case Dimension d:
                        if (!string.IsNullOrEmpty(d.DimensionText) && d.DimensionText != "<>") return "Dimension " + Clip(d.DimensionText);
                        return d is LineAngularDimension2 || d is Point3AngularDimension
                            ? "Dimension " + Num(d.Measurement * 180 / Math.PI) + "°" : "Dimension " + Num(d.Measurement);
                    case Hatch h: return "Hatch " + h.PatternName;
                }
            }
            catch (Exception) { /* fall back to the kind */ }
            return Kind(e);
        }

        static string Clip(string s)
        {
            s = (s ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();
            return s.Length <= 24 ? s : s.Substring(0, 23) + "…";
        }

        static string Num(double v)
        {
            double a = Math.Abs(v);
            return v.ToString(a >= 100 ? "0" : a >= 1 ? "0.##" : "0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>The points the pointer draws along for a new curve (start to end); null for anything else.</summary>
        static List<Point3d> PathOf(Entity e)
        {
            try
            {
                switch (e)
                {
                    case Line l: return new List<Point3d> { l.StartPoint, l.EndPoint };
                    case Polyline pl:
                        var pts = Enumerable.Range(0, Math.Min(pl.NumberOfVertices, 16)).Select(i => pl.GetPoint3dAt(i)).ToList();
                        if (pl.Closed && pts.Count > 2) pts.Add(pts[0]);
                        return pts.Count >= 2 ? pts : null;
                    case Arc _:
                    case Circle _:
                        var curve = (Curve)e;
                        double s = curve.StartParam, t = curve.EndParam;
                        return Enumerable.Range(0, 9).Select(i => curve.GetPointAtParameter(s + (t - s) * i / 8)).ToList();
                }
            }
            catch (Exception) { /* not drawable */ }
            return null;
        }

        // ---------------------------------------------------------------- pointers

        /// <summary>The agent's pointer; created only where it has something to point at.</summary>
        Pointer PointerFor(string agent, SysColor color, bool create, Point3d? at)
        {
            if (_pointers.TryGetValue(agent, out Pointer p))
            {
                p.Color = color;
                return p;
            }
            if (!create || !at.HasValue) return null;
            p = new Pointer { Agent = agent, Color = color, At = at.Value, Goal = at.Value, Slot = _nextSlot++, Seen = DateTime.Now, Since = DateTime.Now };
            _pointers[agent] = p;
            return p;
        }

        /// <summary>A live state from AgentCursors (working, waiting, paused, failed, done) for a pointer already on the drawing.
        /// Working presses: a pulse at the tip.</summary>
        public void SetState(string agent, CursorState state, string text)
        {
            if (agent == null || !OnActiveDocument() || !_pointers.TryGetValue(agent, out Pointer p)) return;
            if (p.State == state && p.Text == (text ?? "")) return;
            if (state == CursorState.Working && p.State != CursorState.Working) AddPulse(p.At, p.Color);
            SetText(p, state, text);
            Relayout();
            Run();
        }

        /// <summary>From the bar's snapshot (500 ms): who waits for AutoCAD, who is in line, who is paused, with live seconds.</summary>
        public void Sync(AgentCursors.View view)
        {
            if (!OnActiveDocument() || _pointers.Count == 0) return;
            foreach (AgentCursors.AgentView a in view.Agents)
            {
                if (!_pointers.ContainsKey(a.Name)) continue;
                int secs = Math.Max(0, (int)a.NowSeconds);
                switch (a.State)
                {
                    case AgentCursors.AgentState.Blocked: SetState(a.Name, CursorState.Waiting, T3Style.WaitingCaption(Host, secs)); break;
                    case AgentCursors.AgentState.Queued: SetState(a.Name, CursorState.Waiting, a.Status); break;
                    case AgentCursors.AgentState.Paused: SetState(a.Name, CursorState.Paused, T3Style.PausedCaption); break;
                    case AgentCursors.AgentState.Working: SetState(a.Name, CursorState.Working, a.Now); break;
                }
            }
        }

        void SetText(Pointer p, CursorState state, string text)
        {
            p.State = state;
            p.Text = text ?? "";
            p.Since = p.Seen = DateTime.Now;
            p.Faded = false;
        }

        string Caption(Pointer p) =>
            p.State == CursorState.Thinking ? T3Style.ThinkingCaption
            : p.State == CursorState.Idle ? ""
            : p.State == CursorState.Failed && !p.Text.StartsWith("Failed", StringComparison.Ordinal) ? T3Style.FailedCaption(p.Text)
            : p.Text;

        /// <summary>Label lengths and places for every pointer and the group chips (CursorLayout: the same rules as Revit and
        /// SketchUp), then each pointer rebuilt where its look changed. Widths are estimates (CharPx per character).</summary>
        void Relayout()
        {
            var items = new List<CursorLayout.Item>();
            foreach (Pointer p in _pointers.Values)
            {
                Point2d tip = ToScreen(p.Goal);
                string caption = Caption(p);
                bool dot = T3Style.LeadMark(p.State).Length > 0;
                items.Add(new CursorLayout.Item
                {
                    Key = p.Agent, Slot = p.Slot, X = tip.X, Y = tip.Y, TargetPx = p.TargetSize < 0 ? -1 : p.TargetSize / _upp,
                    FullW = Width(p.Agent, caption, dot && caption.Length > 0 ? 1 : 0), NameW = Width(p.Agent, null, 0),
                    InitialW = T3Style.LabelH,
                });
            }
            List<CursorLayout.Chip> chips = CursorLayout.Arrange(items, _viewW, _viewH, t => t.Length * CharPx);
            foreach (CursorLayout.Item it in items)
            {
                Pointer p = _pointers[it.Key];
                Point2d tip = ToScreen(p.Goal);
                it.LabelX -= tip.X;   // offsets from the tip: the parts move with it
                it.LabelY -= tip.Y;
                p.Place = it;
                string look = string.Join("|", it.Level, it.InChip, it.DartDx, it.DartDy, it.LabelX, it.LabelY, p.State, Caption(p), p.Faded, _upp, _dark);
                if (look != p.Built) Build(p);
            }
            Erase(_chips);
            foreach (CursorLayout.Chip c in chips)   // a group chip: a square per agent's colour, then "3 agents"
                AddPill(_chips, ScreenToWorld(c.X, c.Y), c.Text, null, c.Keys.Select(k => Argb(_pointers[k].Color)).ToList());
        }

        /// <summary>Screen px → world, on the plane of the drawing (plan view).</summary>
        Point3d ScreenToWorld(double x, double y)
        {
            Point2d centre = new Point2d(_viewW / 2, _viewH / 2);
            using (ViewTableRecord v = _doc.Editor.GetCurrentView())
            {
                Matrix3d toWorld = Matrix3d.Rotation(-v.ViewTwist, v.ViewDirection, v.Target)
                    * Matrix3d.Displacement(v.Target - Point3d.Origin) * Matrix3d.PlaneToWorld(v.ViewDirection);
                var dcs = new Point3d(v.CenterPoint.X + (x - centre.X) * _upp, v.CenterPoint.Y - (y - centre.Y) * _upp, 0);
                Point3d w = dcs.TransformBy(toWorld);
                return new Point3d(w.X, w.Y, 0);
            }
        }

        /// <summary>The solid dart (two triangles, no outline) at the tip, its label pill per the layout, built at p.At.</summary>
        void Build(Pointer p)
        {
            Erase(p.Parts);
            CursorLayout.Item it = p.Place;
            if (it == null) return;
            Point3d o = p.At;
            AcColor ink = p.Faded ? Muted(Argb(p.Color)) : Ink(Argb(p.Color));
            double[] d = T3Style.Dart;   // x0 y0 … x3 y3 in px, y down
            Point3d P(int i) => Px(o, it.DartDx + d[2 * i], it.DartDy + d[2 * i + 1]);
            Add(new Solid(P(0), P(1), P(2)) { Color = ink }, p.Parts);
            Add(new Solid(P(0), P(2), P(3)) { Color = ink }, p.Parts);
            if (!it.InChip)
            {
                string caption = Caption(p);
                Point3d topLeft = Px(o, it.LabelX, it.LabelY);
                if (it.Level == CursorLayout.Level.Full && caption.Length > 0)
                {
                    bool dot = T3Style.LeadMark(p.State).Length > 0;
                    AddPill(p.Parts, topLeft, p.Agent, caption, dot ? new[] { T3Style.LeadColor(p.State, Argb(p.Color), false) } : null);
                }
                else AddPill(p.Parts, topLeft, it.Level == CursorLayout.Level.Initial ? T3Style.Initial(p.Agent) : p.Agent, null, null);
            }
            p.Built = string.Join("|", it.Level, it.InChip, it.DartDx, it.DartDy, it.LabelX, it.LabelY, p.State, Caption(p), p.Faded, _upp, _dark);
        }

        /// <summary>Ease-in-out glide to `to`; returns its length (ms): a short hop is quicker than a long one.</summary>
        double GlideTo(Pointer p, Point3d to)
        {
            p.Legs.Clear();
            p.Leg = null;
            p.Goal = to;
            double px = to.DistanceTo(p.At) / Math.Max(_upp, 1e-12);
            if (px < 0.5) return 0;
            double ms = Math.Max(220, Math.Min(T3Style.GlideMs, 220 + px * 0.8));
            p.Legs.Enqueue(new Leg { From = p.At, To = to, Ms = ms });
            return ms;
        }

        /// <summary>Hop to each new curve's start, then draw along it at DrawPxPerMs. Returns the duration (ms).</summary>
        double DrawAlong(Pointer p, List<List<Point3d>> path)
        {
            p.Legs.Clear();
            p.Leg = null;
            Point3d at = p.At;
            double total = 0;
            int points = 0;
            bool first = true;
            foreach (List<Point3d> pts in path)
            {
                if (points >= MaxPathPoints) break;
                double hop = first ? T3Style.GlideMs : T3Style.HopMs;
                first = false;
                p.Legs.Enqueue(new Leg { From = at, To = pts[0], Ms = hop });
                total += hop;
                at = pts[0];
                foreach (Point3d q in pts.Skip(1))
                {
                    if (++points > MaxPathPoints) break;
                    double ms = Math.Max(60, Math.Min(900, at.DistanceTo(q) / Math.Max(_upp, 1e-12) / T3Style.DrawPxPerMs));
                    p.Legs.Enqueue(new Leg { From = at, To = q, Ms = ms, Draw = true });
                    total += ms;
                    at = q;
                }
            }
            p.Goal = at;
            return total;
        }

        /// <summary>Keep the timer going: 1000 / MaxFps ms while something moves or pulses, 250 ms while cursors only wait.</summary>
        void Run()
        {
            bool moving = _pointers.Values.Any(p => p.Leg != null || p.Legs.Count > 0) || _replay.Count > 0 || _pulses.Count > 0 || _glows.Count > 0;
            _timer.Interval = moving ? 1000 / T3Style.MaxFps : 250;
            _timer.Start();
        }

        void Tick()
        {
            DateTime now = DateTime.Now;
            if (!OnActiveDocument())
            {
                Clear(); // its drawing is not active: nothing of it can be updated
                return;
            }
            // the user zoomed or resized the window: rebuild at the new size so everything keeps its size on screen
            bool relayout = false;
            if (Measure(out double upp, out double w, out double h) && (Math.Abs(upp - _upp) > _upp * 0.02 || Math.Abs(w - _viewW) > 1 || Math.Abs(h - _viewH) > 1))
            {
                _upp = upp; _viewW = w; _viewH = h;
                relayout = true;
            }
            foreach (Pointer p in _pointers.Values) Step(p, now);
            StepPulses(now);
            StepGlows(now);

            if (_replay.Count > 0 && now >= _nextReplay && _doc != null)
            {
                var next = _replay.Dequeue();
                Show(_doc, next.Item1, next.Item2, next.Item3, next.Item4, true);
                _nextReplay = now.AddMilliseconds(ReplayStepMs);
            }
            if (_boxes.Count > 0 && now > _boxesUntil && _replay.Count == 0) ClearBoxes();
            foreach (Pointer p in _pointers.Values.ToList())
            {
                if (p.Leg != null || p.Legs.Count > 0) continue;
                double since = (now - p.Since).TotalSeconds, quiet = (now - p.Seen).TotalSeconds;
                bool busy = p.State == CursorState.Working || p.State == CursorState.Waiting;
                // result → thinking (waiting for its model, like the bar) → idle: name only, muted → gone
                if (p.State == CursorState.Done && since > T3Style.ResultS)
                {
                    p.State = quiet < AgentCursors.ThinkS ? CursorState.Thinking : CursorState.Idle;
                    p.Since = now;
                    relayout = true;
                }
                else if (p.State == CursorState.Thinking && quiet > AgentCursors.ThinkS) { p.State = CursorState.Idle; relayout = true; }
                if (!busy && !p.Faded && quiet > T3Style.IdleFadeS && p.State != CursorState.Thinking) { p.Faded = true; relayout = true; }
                if (_replay.Count == 0 && !busy && quiet > T3Style.IdleHideS)
                {
                    Erase(p.Parts);
                    _pointers.Remove(p.Agent);
                    relayout = true;
                }
            }
            if (relayout) Relayout();
            if (_boxes.Count == 0 && _pointers.Count == 0 && _replay.Count == 0 && _pulses.Count == 0) _timer.Stop();
            else Run();
        }

        /// <summary>Move a pointer along its legs: eased hops that bend a little like a hand on a mouse, straight drawing legs.</summary>
        void Step(Pointer p, DateTime now)
        {
            if (p.Leg == null)
            {
                if (p.Legs.Count == 0) return;
                p.Leg = p.Legs.Dequeue();
                p.LegStart = now;
                p.Trail = null;
                if (p.Leg.Draw)
                {
                    p.Trail = new Line(p.Leg.From, p.Leg.From) { Color = Ink(Argb(p.Color)) };
                    Add(p.Trail, _boxes);
                }
            }
            Leg leg = p.Leg;
            double t = Math.Min(1.0, (now - p.LegStart).TotalMilliseconds / Math.Max(1, leg.Ms));
            Vector3d chord = leg.To - leg.From;
            Point3d next;
            if (leg.Draw) next = leg.From + chord * t;
            else
            {
                double eased = t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
                Vector3d side = chord.Length > 1e-9 ? chord.GetPerpendicularVector().GetNormal() * chord.Length * 0.08 : new Vector3d();
                next = leg.From + chord * eased + side * Math.Sin(Math.PI * eased);
            }
            Matrix3d move = Matrix3d.Displacement(next - p.At);
            foreach (Entity e in p.Parts)
            {
                e.TransformBy(move);
                Tm.UpdateTransient(e, AllViewports);
            }
            p.At = next;
            if (p.Trail != null)
            {
                p.Trail.EndPoint = next;
                try { Tm.UpdateTransient(p.Trail, AllViewports); }
                catch (Exception) { /* erased with the boxes */ }
            }
            if (t >= 1)
            {
                p.Leg = null;
                p.Trail = null;
                if (p.Legs.Count == 0 && p.PulseOnArrive) { p.PulseOnArrive = false; AddPulse(p.At, p.Color); }
            }
        }

        void StepPulses(DateTime now)
        {
            foreach (Pulse x in _pulses.ToList())
            {
                double t = (now - x.Start).TotalMilliseconds / T3Style.PulseMs;
                if (t >= 1)
                {
                    Erase(new List<Entity> { x.Ring });
                    _pulses.Remove(x);
                    continue;
                }
                double eased = 1 - Math.Pow(1 - t, 3);
                x.Ring.Radius = (x.FromPx + (x.ToPx - x.FromPx) * eased) * _upp;
                try { Tm.UpdateTransient(x.Ring, AllViewports); } catch (Exception) { }
            }
        }

        /// <summary>The soft highlight of a new or changed frame: its stroke widens to 3× and back once (HighlightMs).</summary>
        void StepGlows(DateTime now)
        {
            foreach (Glow g in _glows.ToList())
            {
                double t = (now - g.Start).TotalMilliseconds / T3Style.HighlightMs;
                if (t < 0) continue;
                double k = t >= 1 ? 1 : 1 + 2 * Math.Sin(Math.PI * t);
                try
                {
                    g.Frame.ConstantWidth = T3Style.BoxStroke * _upp * k;
                    Tm.UpdateTransient(g.Frame, AllViewports);
                }
                catch (Exception) { }
                if (t >= 1) _glows.Remove(g);
            }
        }

        // ---------------------------------------------------------------- replay / zoom

        public void Replay(Document doc, List<Tuple<string, SysColor, AgentStep, List<ObjectId>>> steps)
        {
            Clear();
            _doc = doc;
            foreach (var s in steps.Skip(Math.Max(0, steps.Count - 20))) _replay.Enqueue(s);
            _nextReplay = DateTime.Now;
            Run();
        }

        public void ZoomTo(Document doc, List<ObjectId> ids, List<Extents3d> extra)
        {
            var ext = new Extents3d();
            bool any = false;
            using (Transaction tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    Extents3d? b;
                    try { b = (tr.GetObject(id, OpenMode.ForRead) as Entity)?.Bounds; }
                    catch (Exception) { continue; }
                    if (!b.HasValue) continue;
                    if (any) ext.AddExtents(b.Value); else ext = b.Value;
                    any = true;
                }
                tr.Commit();
            }
            foreach (Extents3d b in extra)
            {
                if (any) ext.AddExtents(b); else ext = b;
                any = true;
            }
            if (!any) return;
            using (doc.LockDocument()) ViewTools.ZoomTo(doc.Editor, ext.MinPoint, ext.MaxPoint, 1.25);
        }
    }
}
