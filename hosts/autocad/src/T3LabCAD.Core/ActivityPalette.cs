using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.Windows;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace T3LabCAD.Core
{
    /// <summary>The Agent Cursors bar: a dockable AutoCAD palette with each AI app, its goal and tasks, what runs now and the last steps.</summary>
    internal sealed class ActivityPalette : IDisposable
    {
        static readonly Guid PaletteId = new Guid("8C2E6B71-4D3A-4F0E-9B5A-1E7D2C9F3A60");
        readonly PaletteSet _set;
        readonly ActivityView _view;
        bool _disposed;

        public bool Alive => !_disposed;

        public bool Visible
        {
            get
            {
                try { return !_disposed && _set.Visible; }
                catch (Exception) { return false; }
            }
        }

        public ActivityPalette()
        {
            _view = new ActivityView();
            _set = new PaletteSet(T3Style.Title, PaletteId)
            {
                Style = PaletteSetStyles.ShowCloseButton | PaletteSetStyles.ShowAutoHideButton | PaletteSetStyles.ShowPropertiesMenu,
                MinimumSize = new Size(260, 280),
                DockEnabled = DockSides.Left | DockSides.Right,
            };
            _set.Add("Activity", _view);
            SetIcon(ActivityView.Dark());
            _view.ThemeChanged += SetIcon;
            _set.StateChanged += OnStateChanged;
            _set.Visible = true;
        }

        /// <summary>The T3Lab mark (T3 and the orange dot) as the palette's icon, in the bar's ink; replaces the old black T3.</summary>
        void SetIcon(bool dark)
        {
            try
            {
                using (var s = typeof(ActivityPalette).Assembly.GetManifestResourceStream("T3LabCAD.t3lab-" + (dark ? "night" : "paper") + ".ico"))
                    if (s != null && !_disposed) _set.Icon = new Icon(s);
            }
            catch (Exception ex) { Log.Error("agent cursors icon: " + ex.Message); }
        }

        void OnStateChanged(object sender, PaletteSetStateEventArgs e)
        {
            // Hide comes from the X, but also from HIDEPALETTES, clean screen, a workspace switch or no drawing open:
            // the bar just stays closed (T3CURSORS opens it again, or turns Agent Cursors off when it is open).
            if (!_disposed && e.NewState == StateEventIndex.Show) _view.Invalidate(true);   // also after a COLORTHEME switch
        }

        /// <summary>New content; reveal = open the bar if it is closed (refreshes never reopen a bar the user closed).</summary>
        public void Show(AgentCursors.View view, bool reveal)
        {
            if (_disposed) return;
            _view.SetView(view);
            if (reveal && !_set.Visible) _set.Visible = true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                _set.StateChanged -= OnStateChanged;
                _view.Stop();
                _set.Visible = false;
                _set.Dispose();
            }
            catch (Exception) { /* AutoCAD is closing */ }
        }
    }

    /// <summary>
    /// The content of the bar, laid out like T3Lab Revit MCP's bar (docs/agent-cursors-ui.md §8: same order, words and T3Style
    /// colours; COLORTHEME picks light or dark): the T3Lab wordmark and "Agent Cursors" (how many agents and their state at the
    /// right), then per agent a solid card with its dart, name, status, goal, Step n of N with the counts and a thin progress
    /// line, the plan and the line of what runs now; Recent, one row per step (mark, action dot, agent, time); Files; then the
    /// Show on drawing / Follow switches and the grey Pause / Select / Replay / Clear pills. No borders, no rules. One
    /// owner-drawn canvas (scrolls when taller) + controls. The palette's own title bar keeps AutoCAD's close button.
    /// </summary>
    internal sealed class ActivityView : UserControl
    {
        const string Host = "AutoCAD", Place = "drawing";

        sealed class Canvas : Panel
        {
            public Canvas()
            {
                DoubleBuffered = true;
                ResizeRedraw = true;
                AutoScroll = true;
            }

            protected override void OnScroll(ScrollEventArgs se)
            {
                base.OnScroll(se);
                Invalidate();
            }

            protected override void OnMouseWheel(MouseEventArgs e)
            {
                base.OnMouseWheel(e);
                Invalidate();
            }
        }

        /// <summary>
        /// Under the canvas: the two check boxes on one line, then the buttons in equal columns: four in a row when they
        /// fit, else two rows of two (one column only when even that would cut a label). Short buttons (text + 6 px at 100 %).
        /// </summary>
        sealed class Footer : Panel
        {
            float K => DeviceDpi / 96f;

            int S(float px) => (int)Math.Round(px * K);

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                PerformLayout();
            }

            protected override void OnLayout(LayoutEventArgs e)
            {
                base.OnLayout(e);
                Arrange(ClientSize.Width, true);
            }

            /// <summary>
            /// The height the footer needs at this width; with apply it also places the switches and buttons. The bar sets
            /// that height before it lays out the canvas, so the footer never grows past the bottom edge (it used to set its
            /// own Height inside its own layout, after the dock pass, and a narrower bar cut off the second row of buttons).
            /// </summary>
            public int Arrange(int clientWidth, bool apply)
            {
                int pad = S(12), gap = S(6), width = clientWidth - 2 * pad;
                if (width <= 0) return Height;
                int x = pad, y = S(6), line = 0;
                var buttons = new List<Button>();
                foreach (Control c in Controls)
                {
                    if (c is Button b) { buttons.Add(b); continue; }
                    Size size = c.GetPreferredSize(Size.Empty);
                    if (x > pad && x + size.Width > pad + width)
                    {
                        x = pad;
                        y += line + gap;
                        line = 0;
                    }
                    if (apply) c.SetBounds(x, y, size.Width, size.Height);
                    x += size.Width + S(14);
                    line = Math.Max(line, size.Height);
                }
                y += line + S(6);

                if (buttons.Count > 0)
                {
                    int widest = buttons.Max(b => TextRenderer.MeasureText(b.Text, b.Font).Width) + S(24);
                    // the most equal columns in which every label shows whole: 4, else 2, else 1 (a very narrow bar)
                    int cols = buttons.Count;
                    while (cols > 1 && cols * widest + (cols - 1) * gap > width) cols = cols > 2 ? 2 : 1;
                    int w = (width - (cols - 1) * gap) / cols, h = TextRenderer.MeasureText("Ag", Font).Height + S(8);
                    for (int i = 0; i < buttons.Count; i++)
                    {
                        int col = i % cols, row = i / cols;
                        // the last column takes the pixels the division left over, so the right edges line up
                        int bw = col == cols - 1 ? pad + width - (pad + col * (w + gap)) : w;
                        if (apply) buttons[i].SetBounds(pad + col * (w + gap), y + row * (h + gap), bw, h);
                    }
                    int rows = (buttons.Count + cols - 1) / cols;
                    y += rows * h + (rows - 1) * gap;
                }
                return y + S(8);
            }
        }

        /// <summary>Show on drawing / Follow: a 26 × 14 track (cyan when on, T3 Lattice data-1) with a white knob, then the text.</summary>
        sealed class Switch : CheckBox
        {
            public Color On = Color.FromArgb(0x3F, 0xD0, 0xE8), Off = Color.FromArgb(0x2E, 0x2E, 0x33);

            public Switch()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                Cursor = Cursors.Hand;
            }

            float K => DeviceDpi / 96f;

            public override Size GetPreferredSize(Size proposed) =>
                new Size((int)Math.Ceiling(33 * K) + TextRenderer.MeasureText(Text, Font).Width, Math.Max((int)Math.Ceiling(18 * K), Font.Height + 2));

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(Parent?.BackColor ?? BackColor);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float k = K, tw = 26 * k, th = 14 * k, ty = (Height - th) / 2f;
                using (var track = new SolidBrush(Enabled ? (Checked ? On : Off) : Color.FromArgb(110, Checked ? On : Off)))
                    Round(g, track, new RectangleF(0, ty, tw, th), th / 2);
                float d = 10 * k, kx = Checked ? tw - d - 2 * k : 2 * k;
                g.FillEllipse(Brushes.White, kx, ty + 2 * k, d, d);
                TextRenderer.DrawText(g, Text, Font, new Rectangle((int)(tw + 7 * k), 0, Width, Height),
                    Enabled ? ForeColor : Color.FromArgb(115, ForeColor), TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        /// <summary>A grey pill (Pause, Select n, Replay, Clear): no border, the bar's Raised colour; dimmed when disabled.</summary>
        sealed class Pill : Button
        {
            public Pill()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                Cursor = Cursors.Hand;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.Clear(Parent?.BackColor ?? Color.Black);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(Enabled ? BackColor : Color.FromArgb(120, BackColor)))
                    Round(g, b, new RectangleF(0, 0, Width - 1, Height - 1), (Height - 1) / 2f);
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, Enabled ? ForeColor : Color.FromArgb(115, ForeColor),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }

        // no Dock: OnLayout pins the footer to the bottom at the height it needs and gives the canvas (which scrolls) the rest
        readonly Canvas _canvas = new Canvas();
        readonly Footer _buttons = new Footer();
        readonly Button _pause, _select, _replay, _clear;
        readonly CheckBox _onDrawing, _follow;
        readonly ToolTip _tips = new ToolTip();
        readonly Timer _tick = new Timer { Interval = 500 };
        AgentCursors.View _model = new AgentCursors.View();
        DateTime _modelAt = DateTime.Now;
        string _feedTop;      // the newest step drawn
        int _feedShift;       // new steps on top since the last paint: the rows the person scrolled to stay in view
        bool _updating;
        T3Style.Palette _p = T3Style.Dark;
        bool _dark = true;

        readonly Font _font = new Font("Segoe UI", 9f), _bold = new Font("Segoe UI", 9f, FontStyle.Bold), _small = new Font("Segoe UI", 8f),
            _italic = new Font("Segoe UI", 8f, FontStyle.Italic);
        // GDI+ objects are cached per colour (a handful) and disposed with the control: no allocation per repaint
        readonly Dictionary<int, SolidBrush> _brushes = new Dictionary<int, SolidBrush>();
        readonly Dictionary<int, Pen> _pens = new Dictionary<int, Pen>();

        static Color C(uint argb) => AgentCursors.C(argb);

        SolidBrush B(Color c)
        {
            if (!_brushes.TryGetValue(c.ToArgb(), out SolidBrush b)) _brushes[c.ToArgb()] = b = new SolidBrush(c);
            return b;
        }

        SolidBrush B(uint argb) => B(C(argb));

        Pen P(Color c)
        {
            if (!_pens.TryGetValue(c.ToArgb(), out Pen p)) _pens[c.ToArgb()] = p = new Pen(c, 1f);
            return p;
        }

        /// <summary>The action's colour on this bar (T3Style, night values on the dark bar; the same in T3Lab Revit MCP).</summary>
        Color ActionColor(ActionKind kind) => C(T3Style.OnCanvas(T3Style.Action(kind.ToString()), _dark));

        /// <summary>An agent's colour on this bar (night values on the dark bar).</summary>
        Color Role(Color c) => C(T3Style.OnCanvas(0xFF000000u | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B, _dark));

        public ActivityView()
        {
            Font = _font;
            _onDrawing = MakeCheck(T3Style.ShowOn(Place), "show_on_drawing", T3Style.ShowOnTip(Place));
            _follow = MakeCheck(T3Style.Follow, "zoom_to_work", T3Style.FollowTip(Host));
            _pause = MakeButton(T3Style.Pause, T3Style.PauseTip, (s, e) => AgentCursors.SetPaused(!_model.Paused));
            _select = MakeButton(T3Style.Select, T3Style.SelectTip("entity"), (s, e) => AgentCursors.SelectTouched());
            _replay = MakeButton(T3Style.Replay, T3Style.ReplayTip, (s, e) => AgentCursors.Replay());
            _clear = MakeButton(T3Style.Clear, T3Style.ClearTip, (s, e) => AgentCursors.ClearFeed());
            Controls.Add(_canvas);
            Controls.Add(_buttons);
            _canvas.Paint += PaintCanvas;
            _tick.Tick += (s, e) =>
            {
                try
                {
                    // the seconds count, "in line" -> "waiting for AutoCAD", thinking -> idle: a fresh snapshot (main thread)
                    if (_model.Agents.Any(a => a.Working || a.State == AgentCursors.AgentState.Thinking || a.State == AgentCursors.AgentState.Paused))
                    {
                        SetView(AgentCursors.Snapshot());
                        AgentCursors.SyncOverlay(_model);   // the cursors say the same: "Waiting for AutoCAD 8 s", "Paused by you"
                    }
                    else if ((_model.Feed.Count > 0 || _model.Files.Count > 0) && DateTime.Now.Second % 5 == 0) _canvas.Invalidate();   // "3 min ago"
                    if (Dark() != _dark)   // a theme picked in MCP Connection (or COLORTHEME): the bar follows within seconds
                    {
                        ApplyTheme();
                        _canvas.Invalidate();
                    }
                }
                catch (Exception ex) { Log.Error("agent cursors bar tick: " + ex.Message); }
            };
            _tick.Start();
            ApplyTheme();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            PerformLayout();
        }

        /// <summary>The buttons always show: the footer sits on the bottom edge at its full height, the feed scrolls above it.</summary>
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            Size area = ClientSize;
            if (area.Width <= 0 || area.Height <= 0) return;
            int footer = Math.Min(_buttons.Arrange(area.Width, false), area.Height);
            _canvas.SetBounds(0, 0, area.Width, area.Height - footer);
            _buttons.SetBounds(0, area.Height - footer, area.Width, footer);
            _canvas.Invalidate();
        }

        Button MakeButton(string text, string tip, EventHandler click)
        {
            var b = new Pill { Text = text, Margin = Padding.Empty, Padding = Padding.Empty, TextAlign = ContentAlignment.MiddleCenter };
            _tips.SetToolTip(b, tip);
            b.Click += (s, e) =>
            {
                try { click(s, e); }
                catch (Exception ex) { Log.Error("agent cursors button: " + ex.Message); }
            };
            _buttons.Controls.Add(b);
            return b;
        }

        CheckBox MakeCheck(string text, string option, string tip)
        {
            var c = new Switch { Text = text, AutoSize = true, Margin = Padding.Empty };
            _tips.SetToolTip(c, tip);
            c.CheckedChanged += (s, e) => { if (!_updating) AgentCursors.SetOption(option, c.Checked); };
            _buttons.Controls.Add(c);
            return c;
        }

        /// <summary>Raised with the new value when the bar's theme flips (the palette's icon follows).</summary>
        public event Action<bool> ThemeChanged;

        internal static bool Dark()
        {
            bool app = true;
            try { app = Convert.ToInt32(AcApp.GetSystemVariable("COLORTHEME")) == 0; }
            catch (Exception) { }
            return T3Style.BarDark(Log.DataDir, app);   // MCP Connection's Night / Paper, else (Auto) AutoCAD's theme
        }

        void ApplyTheme()
        {
            bool was = _dark;
            _dark = Dark();
            _p = T3Style.For(_dark);
            if (was != _dark) ThemeChanged?.Invoke(_dark);
            BackColor = _canvas.BackColor = _buttons.BackColor = C(_p.Bg);
            foreach (Control c in _buttons.Controls)
            {
                c.ForeColor = C(_p.Text);
                c.BackColor = c is Button ? C(_p.Raised) : C(_p.Bg);
                if (c is Switch sw) { sw.On = C(_p.Info); sw.Off = C(_p.Track); }
                c.Invalidate();
            }
            if (_model.Paused) _pause.BackColor = Color.FromArgb(0x55, C(_p.Warn));
        }

        static string Key(AgentCursors.StepView s) => s == null ? null : s.Agent + "|" + s.Caption + "|" + s.When.Ticks;

        public void SetView(AgentCursors.View view)
        {
            if (_feedTop != null)
            {
                int at = view.Feed.FindIndex(x => Key(x) == _feedTop);
                if (at > 0) _feedShift += at;
            }
            _feedTop = Key(view.Feed.FirstOrDefault());
            _model = view;
            _modelAt = DateTime.Now;
            _updating = true;
            try
            {
                _pause.Text = view.Paused ? T3Style.Resume : T3Style.Pause;
                _onDrawing.Checked = view.ShowOnDrawing;
                _follow.Checked = view.ZoomToWork;
                _follow.Enabled = view.ShowOnDrawing;
                _select.Text = T3Style.SelectLabel(view.Touched);
                _select.Enabled = view.Touched > 0;
                PerformLayout();   // Resume / "Select 3" can change the label widths, so the rows and the footer height
                ApplyTheme();
            }
            finally { _updating = false; }
            _canvas.Invalidate();
        }

        public void Stop()
        {
            _tick.Stop();
            _tick.Dispose();
        }

        // ---------------------------------------------------------------- drawing
        // Every size comes from the fonts and the screen's DPI (S = 96-dpi pixels scaled): at 125 % or 150 % the rows grow
        // with the text instead of overlapping. Text goes through TextRenderer (GDI, like the buttons): Vietnamese marks and
        // ellipsis are drawn the same as in the rest of AutoCAD.

        const TextFormatFlags Flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        const TextFormatFlags OneLine = Flags | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
        const TextFormatFlags Wrapped = Flags | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.EndEllipsis;
        static readonly Size Unbounded = new Size(int.MaxValue, int.MaxValue);
        float _k = 1f;
        int _hFont, _hBold, _hSmall;

        int S(float px) => (int)Math.Round(px * _k);

        static int LineHeight(Graphics g, Font f) => TextRenderer.MeasureText(g, "ẤỹgÁ", f, Unbounded, Flags).Height;

        static int TextWidth(Graphics g, string text, Font f) =>
            string.IsNullOrEmpty(text) ? 0 : TextRenderer.MeasureText(g, text, f, Unbounded, Flags | TextFormatFlags.SingleLine).Width;

        static void Draw(Graphics g, string text, Font f, Color c, int x, int y, int w, int h, TextFormatFlags extra = 0)
        {
            if (w > 0 && !string.IsNullOrEmpty(text)) TextRenderer.DrawText(g, text, f, new Rectangle(x, y, w, h), c, OneLine | extra);
        }

        /// <summary>Wrapped text, at most maxLines lines: its height (drawn only when draw).</summary>
        int Block(Graphics g, bool draw, string text, Font f, Color c, int x, int y, int w, int line, int maxLines)
        {
            if (w <= 0 || string.IsNullOrEmpty(text)) return 0;
            int h = Math.Min(Math.Max(line, TextRenderer.MeasureText(g, text, f, new Size(w, int.MaxValue), Wrapped).Height), line * maxLines);
            if (draw) TextRenderer.DrawText(g, text, f, new Rectangle(x, y, w, h), c, Wrapped);
            return h;
        }

        internal static void Round(Graphics g, Brush b, RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d < 1) { g.FillRectangle(b, r); return; }
            using (var path = new GraphicsPath())
            {
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(b, path);
            }
        }

        void PaintCanvas(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            _k = g.DpiY / 96f;
            _hFont = LineHeight(g, _font);
            _hBold = LineHeight(g, _bold);
            _hSmall = LineHeight(g, _small);
            int pad = S(12), x = pad, inner = Math.Max(S(120), _canvas.ClientSize.Width - 2 * pad);
            int top = _canvas.AutoScrollPosition.Y, y = top + S(10);
            y = Header(g, x, y, inner) + S(10);
            double since = (DateTime.Now - _modelAt).TotalSeconds;
            var agents = _model.Agents.Take(T3Style.AgentRows).ToList();

            if (agents.Count == 0)
            {
                int cx = x + S(12), cw = inner - S(24);
                int h = S(10) + _hBold + S(2) + Block(g, false, T3Style.EmptyHint(Host), _font, C(_p.Muted), cx, 0, cw, _hFont, 4) + S(10);
                Round(g, B(_p.Card), new RectangleF(x, y, inner, h), S(10));
                Draw(g, T3Style.Empty, _bold, C(_p.Text), cx, y + S(10), cw, _hBold);
                Block(g, true, T3Style.EmptyHint(Host), _font, C(_p.Muted), cx, y + S(12) + _hBold, cw, _hFont, 4);
                y += h + S(8);
            }
            else
            {
                foreach (AgentCursors.AgentView agent in agents)
                {
                    int h = Agent(g, false, agent, x, y, inner, since);
                    Round(g, B(_p.Card), new RectangleF(x, y, inner, h), S(10));
                    Agent(g, true, agent, x, y, inner, since);
                    y += h + S(8);
                }
            }

            if (_model.Paused) y += Block(g, true, T3Style.PausedNote, _small, C(_p.Warn), x, y, inner, _hSmall, 3) + S(6);

            // RECENT: every step kept (FeedSize) and FILES: every drawing (FilesMax); the bar scrolls as a whole
            y = SectionHead(g, T3Style.Recent, _model.Feed.Count > 0 ? T3Style.MoreSteps(_model.Feed.Count) : "", x, y, inner);
            if (_model.Feed.Count == 0)
            {
                y += S(4);
                Draw(g, T3Style.NoSteps, _font, C(_p.Muted), x, y, inner, _hFont);
                y += _hFont;
            }
            int shift = Math.Min(_feedShift, _model.Feed.Count), shiftPx = 0, i = 0;
            foreach (AgentCursors.StepView step in _model.Feed)
            {
                int before = y;
                y = FeedRow(g, step, x, y, inner);
                if (i++ < shift) shiftPx += y - before;
            }
            _feedShift = 0;
            if (shiftPx > 0 && top < 0 && _canvas.IsHandleCreated)   // scrolled back: new rows on top push the view down with them
                _canvas.BeginInvoke((Action)(() => _canvas.AutoScrollPosition = new Point(0, -_canvas.AutoScrollPosition.Y + shiftPx)));

            y = SectionHead(g, T3Style.FilesTitle, _model.Files.Count > 0 ? T3Style.MoreFiles(_model.Files.Count) : "", x, y + S(6), inner);
            if (_model.Files.Count == 0)
            {
                y += S(4);
                Draw(g, T3Style.NoFiles, _font, C(_p.Muted), x, y, inner, _hFont);
                y += _hFont;
            }
            foreach (AgentCursors.FileView file in _model.Files) y = FileRow(g, file, x, y, inner);

            // scroll when the agents and the list are taller than the bar (never a horizontal bar)
            int content = y - top + pad;
            if (Math.Abs(_canvas.AutoScrollMinSize.Height - content) > 2 && _canvas.IsHandleCreated)
                _canvas.BeginInvoke((Action)(() => _canvas.AutoScrollMinSize = new Size(0, content)));
        }

        /// <summary>The T3Lab wordmark (its orange dot is the bar's only orange) and at the right how many agents and what they
        /// do ("2 agents · Working"); "Agent Cursors" is the palette's caption only: returns the y below it.</summary>
        int Header(Graphics g, int x, int y, int w)
        {
            List<AgentCursors.AgentView> all = _model.Agents;
            bool working = all.Any(a => a.State == AgentCursors.AgentState.Working);
            bool waiting = all.Any(a => a.State == AgentCursors.AgentState.Queued || a.State == AgentCursors.AgentState.Blocked);
            bool thinking = all.Any(a => a.State == AgentCursors.AgentState.Thinking);
            int rowH = Math.Max(_hBold, S(16));
            float markH = S((float)T3Style.WordmarkPx);
            Wordmark(g, x, y + (rowH - markH) / 2f, markH, C(_p.Text));
            string right = all.Count == 0 ? "" : T3Style.AgentsSummary(all.Count) + " · " + T3Style.Overall(_model.Paused, working, waiting, thinking);
            int rw = TextWidth(g, right, _small);
            Draw(g, right, _small, C(_model.Paused || (!working && waiting) ? _p.Warn : _p.Muted), x + w - rw, y, rw, rowH, TextFormatFlags.Right);
            return y + rowH;
        }

        GraphicsPath _wordmark;

        /// <summary>The wordmark's letters (T3Style.WordmarkPath, SVG units) in ink, its dot in the signal orange, height h px.</summary>
        void Wordmark(Graphics g, float x, float y, float h, Color ink)
        {
            if (_wordmark == null) _wordmark = SvgPath(T3Style.WordmarkPath);
            float k = h / (float)T3Style.WordmarkH;
            GraphicsState saved = g.Save();
            g.TranslateTransform(x, y - (float)T3Style.WordmarkTop * k);
            g.ScaleTransform(k, k);
            g.FillPath(B(ink), _wordmark);
            float r = (float)T3Style.WordmarkDotR;
            g.FillEllipse(B(T3Style.Signal), (float)T3Style.WordmarkDotX - r, (float)T3Style.WordmarkDotY - r, 2 * r, 2 * r);
            g.Restore(saved);
        }

        /// <summary>An SVG path with absolute M, L, H, V, Q and Z (the wordmark's) as a GDI+ path.</summary>
        internal static GraphicsPath SvgPath(string d)
        {
            var path = new GraphicsPath(FillMode.Winding);
            var tokens = System.Text.RegularExpressions.Regex.Matches(d, @"[MLHVQZ]|-?\d*\.?\d+").Cast<System.Text.RegularExpressions.Match>().Select(m => m.Value).ToList();
            int i = 0;
            char cmd = 'M';
            PointF at = PointF.Empty, start = PointF.Empty;
            float N() => float.Parse(tokens[i++], System.Globalization.CultureInfo.InvariantCulture);
            while (i < tokens.Count)
            {
                if (char.IsLetter(tokens[i][0])) cmd = tokens[i++][0];
                switch (cmd)
                {
                    case 'M': path.StartFigure(); at = start = new PointF(N(), N()); cmd = 'L'; break;
                    case 'L': { var p = new PointF(N(), N()); path.AddLine(at, p); at = p; break; }
                    case 'H': { var p = new PointF(N(), at.Y); path.AddLine(at, p); at = p; break; }
                    case 'V': { var p = new PointF(at.X, N()); path.AddLine(at, p); at = p; break; }
                    case 'Q':
                        {
                            var c = new PointF(N(), N());
                            var p = new PointF(N(), N());
                            // the quadratic as a cubic: control points 2/3 of the way to c
                            path.AddBezier(at, new PointF(at.X + 2f / 3 * (c.X - at.X), at.Y + 2f / 3 * (c.Y - at.Y)),
                                new PointF(p.X + 2f / 3 * (c.X - p.X), p.Y + 2f / 3 * (c.Y - p.Y)), p);
                            at = p;
                            break;
                        }
                    case 'Z': path.CloseFigure(); at = start; break;
                    default: i++; break;
                }
            }
            return path;
        }

        /// <summary>The agent's status at the right of its name, and its colour.</summary>
        string Status(AgentCursors.AgentView agent, double since, out Color color)
        {
            int secs = (int)(agent.NowSeconds + since);
            switch (agent.State)
            {
                case AgentCursors.AgentState.Working: color = C(_p.Ok); return $"Working {secs} s";
                case AgentCursors.AgentState.Blocked: color = C(_p.Warn); return T3Style.WaitingCaption(Host, secs);
                case AgentCursors.AgentState.Queued:
                case AgentCursors.AgentState.Paused: color = C(_p.Warn); return agent.Status;
                case AgentCursors.AgentState.Thinking: color = Color.Empty; return T3Style.ThinkingCaption;
                default:
                    color = Color.Empty;   // no dot
                    return agent.LastEnd.HasValue ? "Idle · " + T3Style.Ago(agent.LastEnd.Value) : "Idle";
            }
        }

        /// <summary>One agent's card: dart, name and status; goal; Step n of N and the counts; a thin progress line; the plan;
        /// the line of what runs now (action dot, verb, subject; yellow while it waits). Its height.</summary>
        int Agent(Graphics g, bool draw, AgentCursors.AgentView agent, int x0, int y0, int width, double since)
        {
            int x = x0 + S(12), w = width - S(24), y = y0 + S(10), indent = S(21);
            Color role = Role(agent.Color);

            // name row: dart, name (cut with … before it reaches the status), status with its dot
            string status = Status(agent, since, out Color sc);
            bool dot = sc != Color.Empty;
            int dotW = dot ? S(12) : 0, sw = Math.Min(TextWidth(g, status, _small) + dotW, w / 2), rowH = Math.Max(_hBold, S(15));
            if (draw)
            {
                Dart(g, role, x, y + (rowH - S(13)) / 2f);
                Draw(g, agent.Name, _bold, C(_p.Text), x + indent, y, w - indent - sw - S(8), rowH);
                if (dot)
                {
                    float d = S(6);
                    g.FillEllipse(B(sc), x + w - sw, y + (rowH - d) / 2f, d, d);
                }
                Draw(g, status, _small, dot ? C(_p.Text2) : C(_p.Muted), x + w - sw + dotW, y, sw - dotW, rowH, TextFormatFlags.Right);
            }
            y += rowH + S(2);

            if (!string.IsNullOrEmpty(agent.Goal))
                y += Block(g, draw, agent.Goal, _font, C(_p.Text), x + indent, y, w - indent, _hFont, 3) + S(4);

            // "Step 2 of 4" left, "12 calls · 4 changes" right (the counts alone when there is no plan)
            bool plan = agent.Tasks != null && agent.Tasks.Count > 0;
            string counts = T3Style.Counts(agent.Calls, agent.Changes);
            if (draw)
            {
                if (plan)
                {
                    int cw = TextWidth(g, counts, _small);
                    Draw(g, T3Style.StepOf(agent.Step, agent.Tasks.Count, agent.PlanDone), _small, C(_p.Muted), x + indent, y, w - indent - cw - S(6), _hSmall);
                    Draw(g, counts, _small, C(_p.Muted), x + w - cw, y, cw, _hSmall, TextFormatFlags.Right);
                }
                else Draw(g, counts, _small, C(_p.Muted), x + indent, y, w - indent, _hSmall);
            }
            y += _hSmall + S(4);

            if (plan)
            {
                int done = agent.PlanDone ? agent.Tasks.Count : Math.Max(0, Math.Min(agent.Tasks.Count, agent.Step - 1));
                float part = agent.PlanDone ? 1f : (done + 0.5f) / agent.Tasks.Count;
                int barH = Math.Max(2, S(3)), barW = w - indent;
                if (draw)
                {
                    Round(g, B(_p.Track), new RectangleF(x + indent, y, barW, barH), barH / 2f);
                    Round(g, B(role), new RectangleF(x + indent, y, barW * part, barH), barH / 2f);
                }
                y += barH + S(6);

                int markW = TextWidth(g, "✓", _font) + S(6), taskH = Math.Max(_hFont, _hBold) + S(3);
                for (int i = 0; i < agent.Tasks.Count; i++)
                {
                    bool isDone = agent.PlanDone || i < agent.Step - 1, now = !agent.PlanDone && i == agent.Step - 1;
                    if (draw)
                    {
                        Color ink = now ? C(_p.Text) : C(_p.Muted);
                        if (now)
                        {
                            float d = S(6);
                            g.FillEllipse(B(role), x + indent + S(1), y + (taskH - d) / 2f, d, d);
                        }
                        else Draw(g, T3Style.TaskMark(isDone, false), _font, isDone ? C(_p.Ok) : C(_p.Faint), x + indent, y, markW, taskH);
                        Draw(g, agent.Tasks[i], now ? _bold : _font, ink, x + indent + markW, y, w - indent - markW, taskH);
                    }
                    y += taskH;
                }
            }

            if (agent.Working && agent.Now != null)
            {
                // the line of what runs now: the action's dot, the verb muted, the subject; yellow while it waits
                bool waits = agent.State == AgentCursors.AgentState.Queued || agent.State == AgentCursors.AgentState.Blocked;
                Color ac = waits ? C(_p.Warn) : ActionColor(agent.NowAction);
                string head = agent.State == AgentCursors.AgentState.Queued
                    ? "In line · " + (agent.Behind != null ? "after " + agent.Behind : "waiting its turn") + (agent.Ahead > 0 ? $", {agent.Ahead} more ahead" : "")
                    : agent.State == AgentCursors.AgentState.Blocked ? $"Waiting · {Host} is busy (a dialog or a long operation)"
                    : agent.NowAction.ToString();
                y += S(6);
                int lineH = Math.Max(_hBold, _hFont);
                if (draw)
                {
                    float d = S(6);
                    g.FillEllipse(B(ac), x + S(1), y + (lineH - d) / 2f, d, d);
                    int hx = x + S(13), hw = Math.Min(TextWidth(g, head, _font), (w - S(13)) / 2);
                    Draw(g, head, _font, C(_p.Muted), hx, y, hw, lineH);
                    Draw(g, agent.Now, _bold, C(_p.Text), hx + hw + S(6), y, x + w - hx - hw - S(6), lineH);
                }
                y += lineH;
            }
            return y - y0 + S(10);
        }

        /// <summary>"Recent" … "30 steps" (no rule under it): the y below it.</summary>
        int SectionHead(Graphics g, string title, string more, int x, int y, int w)
        {
            y += S(6);
            int mw = TextWidth(g, more, _small);
            Draw(g, title, _small, C(_p.Muted), x, y, w - mw - S(6), _hSmall);
            Draw(g, more, _small, C(_p.Muted), x + w - mw, y, mw, _hSmall, TextFormatFlags.Right);
            return y + _hSmall + S(4);
        }

        /// <summary>One drawing of FILES: name (bold when active) … background tag, "3 calls · 12 s", a dot per agent.</summary>
        int FileRow(Graphics g, AgentCursors.FileView f, int x, int y, int w)
        {
            int rowH = _hFont + S(6), right = x + w, dot = Math.Max(6, S(8));
            for (int i = Math.Min(f.Agents.Count, 4) - 1; i >= 0; i--)
            {
                right -= dot;
                g.FillEllipse(B(Role(f.Agents[i])), right, y + (rowH - dot) / 2f, dot, dot);
                right -= S(3);
            }
            string meta = T3Style.FileMeta(f.Calls, f.When);
            int mw = TextWidth(g, meta, _small);
            right -= mw + S(4);
            Draw(g, meta, _small, C(_p.Muted), right, y, mw, rowH);
            // the name, then a grey "background" pill right after it
            int tagW = f.Background ? TextWidth(g, T3Style.BackgroundTag, _small) + S(10) : 0;
            int nameW = Math.Min(TextWidth(g, f.Name, f.Active ? _bold : _font) + S(2), right - x - S(6) - (tagW > 0 ? tagW + S(6) : 0));
            Draw(g, f.Name, f.Active ? _bold : _font, C(_p.Text), x, y, nameW, rowH);
            if (f.Background)
            {
                int th = _hSmall + S(2), tx = x + nameW + S(6);
                Round(g, B(_p.Raised), new RectangleF(tx, y + (rowH - th) / 2f, tagW, th), S(4));
                Draw(g, T3Style.BackgroundTag, _small, C(_p.Muted), tx, y + (rowH - th) / 2, tagW, th, TextFormatFlags.HorizontalCenter);
            }
            return y + rowH;
        }

        /// <summary>One step of Recent: mark, the action's dot, caption … "Claude · 12 s"; a second line for an error or changes.</summary>
        int FeedRow(Graphics g, AgentCursors.StepView step, int x, int y, int w)
        {
            string state = step.State.ToString();
            int rowH = _hFont + S(6), markW = TextWidth(g, "✕", _small) + S(4), d = S(6), cx = x + markW + d + S(6);
            Draw(g, T3Style.Mark(state), _small, C(T3Style.MarkColor(state, _p)), x, y, markW, rowH);
            g.FillEllipse(B(ActionColor(step.Action)), x + markW, y + (rowH - d) / 2f, d, d);

            string who = (string.IsNullOrEmpty(step.Agent) ? "" : step.Agent + " · ") + T3Style.AgoShort(step.When);
            int tw = Math.Min(TextWidth(g, who, _small), w / 2), right = x + w - tw;
            Draw(g, who, _small, C(_p.Muted), right, y, tw, rowH, TextFormatFlags.Right);
            Draw(g, step.Caption, _font, C(_p.Text), cx, y, right - cx - S(6), rowH);
            y += rowH;

            string detail = step.State == StepState.Ok
                ? (step.Changed > 0 ? T3Style.Detail(state, step.Changed, step.Seconds, step.Error) : "")
                : T3Style.Detail(state, step.Changed, step.Seconds, step.Error);
            if (detail.Length > 0)
            {
                Color dc = step.State == StepState.Ok ? C(_p.Muted) : C(T3Style.MarkColor(state, _p));
                y += Block(g, true, detail, _small, dc, cx, y - S(3), x + w - cx, _hSmall, 2);
            }
            return y + S(2);
        }

        /// <summary>The agent's avatar on the bar: the same solid dart it moves over the drawing (13 px at 100 %).</summary>
        void Dart(Graphics g, Color color, float x, float y)
        {
            double[] d = T3Style.Dart;
            var pts = new PointF[4];
            for (int i = 0; i < 4; i++) pts[i] = new PointF(x + (float)d[2 * i] * _k, y + (float)d[2 * i + 1] * _k);
            g.FillPolygon(B(color), pts);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _font.Dispose();
                _bold.Dispose();
                _small.Dispose();
                _italic.Dispose();
                _wordmark?.Dispose();
                _tips.Dispose();
                foreach (SolidBrush b in _brushes.Values) b.Dispose();
                foreach (Pen p in _pens.Values) p.Dispose();
                _brushes.Clear();
                _pens.Clear();
            }
            base.Dispose(disposing);
        }
    }
}
