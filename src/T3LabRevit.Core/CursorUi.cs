using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace T3LabRevit.Core
{
    /// <summary>
    /// The Agent Cursors windows, code-built WPF on their own STA thread with their own Dispatcher, so the bar keeps
    /// ticking ("Working 8 s") while Revit's main thread runs a long call. Two windows: the bar (Hud) and a click-through
    /// canvas over Revit's main window (Overlay) for the cursors and boxes. Both are Topmost without an owner (an owner on
    /// another thread couples the input queues), so they hide whenever Revit is not the foreground app or is minimized.
    /// Everything here is fed plain data; no Revit API call ever happens on this thread.
    /// </summary>
    internal static class CursorUi
    {
        internal sealed class Rect { public double L, T, R, B; }

        internal sealed class Box
        {
            public double L, T, R, B;
            public string Label;
            public bool Deleted;
            public Color Color = ToMedia(T3Style.Action("Read"));   // created, changed, deleted or read (T3Style)
            public string Action = "Read";                            // Create, Modify, Delete or Read: the box label's verb
        }

        /// <summary>A curve the cursor draws along (screen px, physical), start to end.</summary>
        internal sealed class Seg
        {
            public readonly List<Point> Points = new List<Point>();
        }

        internal sealed class Frame
        {
            public string Agent, Caption, Subject;     // Subject: what was made ("Wall 3450 × 200"), null = say the Caption
            public Color Color;
            public ActionKind Action;
            public bool Failed, Change;
            public bool DarkCanvas;                    // Revit's view background is dark: cursors use the night colours
            public readonly List<Rect> Views = new List<Rect>();
            public readonly List<Box> Boxes = new List<Box>();
            public readonly List<Seg> Path = new List<Seg>();
        }

        static Dispatcher _ui;
        static Hud _hud;
        static Overlay _overlay;
        static volatile bool _hudVisible;

        public static bool HudVisible => _hudVisible;

        static void Post(Action action)
        {
            try
            {
                EnsureThread();
                _ui?.BeginInvoke(DispatcherPriority.Normal, (Action)(() =>
                {
                    try { action(); }
                    catch (Exception ex) { Log.Error("agent cursors ui: " + ex); }
                }));
            }
            catch (Exception ex) { Log.Error("agent cursors ui thread: " + ex.Message); }
        }

        static void EnsureThread()
        {
            if (_ui != null) return;
            var ready = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                _ui = Dispatcher.CurrentDispatcher;
                // an exception on this thread (a timer, a layout pass) would end Revit: log it and keep the thread
                _ui.UnhandledException += (s, e) =>
                {
                    Log.Error("agent cursors ui: " + e.Exception);
                    e.Handled = true;
                };
                ready.Set();
                Dispatcher.Run();
            }) { IsBackground = true, Name = "T3Lab Agent Cursors" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait(5000);
        }

        public static void ShowBar(AgentCursors.View view, bool reveal) => Post(() =>
        {
            if (_hud == null) _hud = new Hud();
            _hud.SetView(view);
            if (reveal) _hud.UserClosed = false;
            if (!_hud.UserClosed) _hud.Reveal();
            _hudVisible = !_hud.UserClosed;
        });

        public static void ShowFrame(Frame frame) => Post(() =>
        {
            if (_overlay == null) _overlay = new Overlay();
            _overlay.Show(frame);
        });

        /// <summary>Retag an agent's cursor that is already on screen (no cursor is created here: it has no place yet).</summary>
        public static void PointerState(string agent, T3Style.CursorState state, string text) => Post(() => _overlay?.SetState(agent, state, text));

        public static void ClearModel() => Post(() => _overlay?.Clear());

        /// <summary>Bar button Replay: frames shown one after the other.</summary>
        public static void Replay(List<Frame> frames) => Post(() =>
        {
            if (_overlay == null) _overlay = new Overlay();
            _overlay.Replay(frames);
        });

        public static void Toast(string text) => Post(() => _hud?.Toast(text));

        public static void HideAll() => Post(() =>
        {
            _hud?.Close();
            _hud = null;
            _overlay?.Close();
            _overlay = null;
            _hudVisible = false;
        });

        public static void Shutdown()
        {
            Dispatcher ui = _ui;
            if (ui == null) return;
            try
            {
                ui.Invoke((Action)(() =>
                {
                    try { _hud?.Close(); _overlay?.Close(); } catch (Exception) { }
                    _hud = null;
                    _overlay = null;
                }), TimeSpan.FromSeconds(2));
                ui.BeginInvokeShutdown(DispatcherPriority.Normal);
            }
            catch (Exception) { /* Revit is closing */ }
            _ui = null;
            _hudVisible = false;
        }

        internal static void SetHudVisible(bool v) => _hudVisible = v;

        // ---------------------------------------------------------------- shared

        /// <summary>The action's colour (T3Style, the same in T3Lab CAD MCP).</summary>
        public static Color ActionColor(ActionKind kind) => ToMedia(T3Style.Action(kind.ToString()));

        internal static Color ToMedia(uint argb) => AgentCursors.C(argb);

        internal static SolidColorBrush B(Color c, byte alpha = 255)
        {
            var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            b.Freeze();
            return b;
        }

        internal static SolidColorBrush Hex(uint argb)
        {
            var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
            b.Freeze();
            return b;
        }

        // ---------------------------------------------------------------- Win32

        internal static class Native
        {
            [StructLayout(LayoutKind.Sequential)]
            public struct RECT { public int Left, Top, Right, Bottom; }

            [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
            [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
            [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
            [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
            [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int index);
            [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int index, int value);
            [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hWnd);

            public const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;

            static readonly uint Pid = (uint)Process.GetCurrentProcess().Id;

            public static double Scale(IntPtr hwnd)
            {
                try
                {
                    uint dpi = GetDpiForWindow(hwnd);
                    return dpi >= 48 ? dpi / 96.0 : 1.0;
                }
                catch (Exception) { return 1.0; }   // before Windows 10 1607
            }

            /// <summary>Revit (or one of our windows) is the foreground app and Revit is not minimized.</summary>
            public static bool RevitInFront()
            {
                IntPtr main = Entry.MainWindow;
                if (main != IntPtr.Zero && IsIconic(main)) return false;
                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero) return true;
                GetWindowThreadProcessId(fg, out uint pid);
                return pid == Pid;
            }

            public static void AddExStyle(Window w, int flags)
            {
                IntPtr h = new WindowInteropHelper(w).Handle;
                if (h != IntPtr.Zero) SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | flags);
            }
        }

        // ---------------------------------------------------------------- the bar

        /// <summary>
        /// The bar (docs/agent-cursors-ui.md §8, the same layout as T3Lab CAD MCP's palette and SketchUp's bar; Revit's theme
        /// picks light or dark): the T3Lab wordmark and "Agent Cursors", a solid card per agent (its dart, name, status, goal,
        /// Step n of N with a thin progress line, the plan, the action that runs now), Recent, Files, then the Show on model /
        /// Follow switches and the grey Pause / Select / Replay / Clear pills. No borders and no rules between parts.
        /// </summary>
        sealed class Hud
        {
            const string Host = "Revit", Place = "model";
            const double BarW = 340, Pad = 16;
            /// <summary>Room round the card for its shadow: the window is borderless (AllowsTransparency), so Windows
            /// draws no frame or shadow and the card needs its own, or it melts into Revit's white UI.</summary>
            const double Shade = 12;
            /// <summary>The card's edge: a step darker than the Line hairline (EBEBEB is lost on white) / lighter on Night.</summary>
            const uint EdgePaper = 0xFFD9D9DE, EdgeNight = 0xFF34343A;
            readonly Window _win;
            readonly Border _frame, _shadow;
            const double FeedRowH = 40, FileRowH = 26;   // px: FeedShown / FilesShown rows show, the rest scroll
            readonly StackPanel _agents = new StackPanel(), _feed = new StackPanel(), _files = new StackPanel();
            readonly ScrollViewer _feedScroll, _filesScroll;
            readonly TextBlock _title, _recent, _feedMore, _filesTitle, _filesMore, _toast, _paused;
            readonly Path _wordmark;
            readonly Ellipse _wordmarkDot;
            string _feedTop;      // the newest step drawn: a new one on top moves the offset so the rows scrolled to stay
            readonly Button _close, _pause, _select, _replay, _clear;
            readonly CheckBox _onModel, _follow;
            readonly DispatcherTimer _tick;
            AgentCursors.View _view = new AgentCursors.View();
            T3Style.Palette _p = T3Style.Light;
            bool? _themed;
            bool _updating, _placed, _hiddenForFocus;
            int _idleTicks;
            DateTime _toastUntil;
            public bool UserClosed;

            public Hud()
            {
                _win = new Window
                {
                    Title = T3Style.Title, Width = BarW + 2 * Shade, SizeToContent = SizeToContent.Height,
                    WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                    ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true, ShowActivated = false,
                    FontFamily = new FontFamily("Segoe UI"), FontSize = 12,
                };
                _win.SourceInitialized += (s, e) => Native.AddExStyle(_win, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
                _win.Closed += (s, e) => _tick?.Stop();

                var root = new StackPanel();
                // header: the wordmark (its orange dot is the only orange), "Agent Cursors", a round close; drag to move
                var header = new DockPanel { Margin = new Thickness(Pad, 14, 12, 10), Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
                header.MouseLeftButtonDown += (s, e) => { try { _win.DragMove(); } catch (Exception) { } };
                _close = RoundButton("✕", T3Style.CloseTip);
                _close.Click += (s, e) => { UserClosed = true; _win.Hide(); SetHudVisible(false); };
                DockPanel.SetDock(_close, Dock.Right);
                header.Children.Add(_close);
                var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                double k = T3Style.WordmarkPx / T3Style.WordmarkH;
                var mark = new Canvas { Width = T3Style.WordmarkW * k, Height = T3Style.WordmarkPx, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                _wordmark = new Path
                {
                    Data = Geometry.Parse(T3Style.WordmarkPath),
                    RenderTransform = new MatrixTransform(k, 0, 0, k, 0, -T3Style.WordmarkTop * k),
                };
                double r = T3Style.WordmarkDotR * k;
                _wordmarkDot = new Ellipse { Width = 2 * r, Height = 2 * r, Fill = B(AgentCursors.C(T3Style.Signal)) };
                Canvas.SetLeft(_wordmarkDot, T3Style.WordmarkDotX * k - r);
                Canvas.SetTop(_wordmarkDot, (T3Style.WordmarkDotY - T3Style.WordmarkTop) * k - r);
                mark.Children.Add(_wordmark);
                mark.Children.Add(_wordmarkDot);
                title.Children.Add(mark);
                _title = new TextBlock { Text = T3Style.Heading, FontWeight = FontWeights.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
                title.Children.Add(_title);
                header.Children.Add(title);
                root.Children.Add(header);

                _agents.Margin = new Thickness(12, 0, 12, 0);
                root.Children.Add(_agents);
                _paused = new TextBlock { Text = T3Style.PausedNote, TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(Pad, 0, Pad, 8), Visibility = Visibility.Collapsed };
                root.Children.Add(_paused);
                _recent = new TextBlock { Text = T3Style.Recent, FontSize = 11 };
                _feedMore = new TextBlock { FontSize = 11 };
                root.Children.Add(SectionHead(_recent, _feedMore));
                _feedScroll = Scroller(_feed, T3Style.FeedShown * FeedRowH);
                root.Children.Add(_feedScroll);
                _filesTitle = new TextBlock { Text = T3Style.FilesTitle, FontSize = 11 };
                _filesMore = new TextBlock { FontSize = 11 };
                root.Children.Add(SectionHead(_filesTitle, _filesMore));
                _filesScroll = Scroller(_files, T3Style.FilesShown * FileRowH);
                root.Children.Add(_filesScroll);

                var opts = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(Pad, 6, Pad, 10) };
                _onModel = new CheckBox { Content = T3Style.ShowOn(Place), Margin = new Thickness(0, 0, 16, 0), ToolTip = T3Style.ShowOnTip(Place), Focusable = false, Cursor = Cursors.Hand };
                _onModel.Click += (s, e) => { if (!_updating) AgentCursors.SetOption("show_on_model", _onModel.IsChecked == true); };
                _follow = new CheckBox { Content = T3Style.Follow, ToolTip = T3Style.FollowTip(Host), Focusable = false, Cursor = Cursors.Hand };
                _follow.Click += (s, e) => { if (!_updating) AgentCursors.SetOption("follow", _follow.IsChecked == true); };
                opts.Children.Add(_onModel);
                opts.Children.Add(_follow);
                root.Children.Add(opts);

                var buttons = new WrapPanel { Margin = new Thickness(Pad - 6, 0, Pad, 14) };
                _pause = Pill(T3Style.Pause, T3Style.PauseTip);
                _pause.Click += (s, e) => AgentCursors.SetPaused(!_view.Paused);
                _select = Pill(T3Style.Select, T3Style.SelectTip("element"));
                _select.Click += (s, e) => AgentCursors.SelectTouched(true);
                _replay = Pill(T3Style.Replay, T3Style.ReplayTip);
                _replay.Click += (s, e) => AgentCursors.Replay();
                _clear = Pill(T3Style.Clear, T3Style.ClearTip);
                _clear.Click += (s, e) => AgentCursors.ClearFeed();
                foreach (Button b in new[] { _pause, _select, _replay, _clear }) buttons.Children.Add(b);
                root.Children.Add(buttons);

                _toast = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(Pad, 0, Pad, 12), Visibility = Visibility.Collapsed };
                root.Children.Add(_toast);

                // the card: a 1 px edge and a soft shadow drawn by a twin behind it (the shadow is not put on the card
                // itself, so the text stays sharp and the effect does not redraw with every row)
                _frame = new Border { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Child = root };
                _shadow = new Border
                {
                    CornerRadius = new CornerRadius(12),
                    Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Direction = 270, Color = Colors.Black },
                };
                var card = new Grid { Margin = new Thickness(Shade) };
                card.Children.Add(_shadow);
                card.Children.Add(_frame);
                _win.Content = card;

                _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _tick.Tick += (s, e) =>
                {
                    try { OnTick(); }
                    catch (Exception ex) { Log.Error("agent cursors bar tick: " + ex.Message); }
                };
                _tick.Start();
            }

            SolidColorBrush P(uint argb, byte alpha = 255) => B(AgentCursors.C(argb), alpha);

            /// <summary>"Recent" on the left, "30 steps" on the right.</summary>
            static UIElement SectionHead(TextBlock left, TextBlock right)
            {
                var head = new DockPanel { Margin = new Thickness(Pad, 8, Pad, 4) };
                DockPanel.SetDock(right, Dock.Right);
                head.Children.Add(right);
                head.Children.Add(left);
                return head;
            }

            /// <summary>A list that shows at most maxHeight px and scrolls the rest (the bar keeps its height).</summary>
            static ScrollViewer Scroller(StackPanel content, double maxHeight) => new ScrollViewer
            {
                Content = content, MaxHeight = maxHeight, Margin = new Thickness(Pad, 0, Pad - 4, 6), Padding = new Thickness(0, 0, 4, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false, PanningMode = PanningMode.VerticalOnly,
            };

            static ControlTemplate Chrome(double radius)
            {
                var border = new FrameworkElementFactory(typeof(Border));
                border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
                border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
                border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
                var content = new FrameworkElementFactory(typeof(ContentPresenter));
                content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                border.AppendChild(content);
                return new ControlTemplate(typeof(Button)) { VisualTree = border };
            }

            /// <summary>A grey pill (Pause, Select n, Replay, Clear): no border, the bar's Raised colour.</summary>
            static Button Pill(string text, string tip) => new Button
            {
                Content = text, ToolTip = tip, Padding = new Thickness(12, 3, 12, 4), Margin = new Thickness(6, 0, 0, 6),
                Focusable = false, Cursor = Cursors.Hand, Template = Chrome(11),
            };

            /// <summary>The round grey close button.</summary>
            static Button RoundButton(string text, string tip) => new Button
            {
                Content = text, ToolTip = tip, Width = 22, Height = 22, FontSize = 10, Padding = new Thickness(0),
                Focusable = false, Cursor = Cursors.Hand, Template = Chrome(11), VerticalAlignment = VerticalAlignment.Center,
            };

            /// <summary>A switch for Show on model / Follow: a 26 × 14 track, cyan when on (T3 Lattice data-1), a white knob.</summary>
            static ControlTemplate Switch(SolidColorBrush on, SolidColorBrush off)
            {
                var row = new FrameworkElementFactory(typeof(StackPanel));
                row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
                row.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
                var track = new FrameworkElementFactory(typeof(Border)) { Name = "track" };
                track.SetValue(FrameworkElement.WidthProperty, 26.0);
                track.SetValue(FrameworkElement.HeightProperty, 14.0);
                track.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
                track.SetValue(Border.BackgroundProperty, off);
                track.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                var knob = new FrameworkElementFactory(typeof(Ellipse)) { Name = "knob" };
                knob.SetValue(FrameworkElement.WidthProperty, 10.0);
                knob.SetValue(FrameworkElement.HeightProperty, 10.0);
                knob.SetValue(Shape.FillProperty, Brushes.White);
                knob.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 0, 2, 0));
                knob.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
                knob.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                track.AppendChild(knob);
                row.AppendChild(track);
                var content = new FrameworkElementFactory(typeof(ContentPresenter));
                content.SetValue(FrameworkElement.MarginProperty, new Thickness(7, 0, 0, 0));
                content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                row.AppendChild(content);
                var t = new ControlTemplate(typeof(CheckBox)) { VisualTree = row };
                var isOn = new Trigger { Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Value = true };
                isOn.Setters.Add(new Setter(Border.BackgroundProperty, on, "track"));
                isOn.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right, "knob"));
                t.Triggers.Add(isOn);
                var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
                disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45));
                t.Triggers.Add(disabled);
                return t;
            }

            public void Reveal()
            {
                if (!_placed)
                {
                    _placed = true;
                    if (Native.GetWindowRect(Entry.MainWindow, out Native.RECT r) && r.Right > r.Left)
                    {
                        double s = Native.Scale(Entry.MainWindow);
                        _win.Left = r.Right / s - _win.Width - 24 + Shade;   // the card, not its shadow, sits 24 px in
                        _win.Top = r.Top / s + 150 - Shade;
                    }
                    else { _win.Left = SystemParameters.WorkArea.Right - _win.Width - 24 + Shade; _win.Top = 150 - Shade; }
                }
                if (!_win.IsVisible && Native.RevitInFront()) _win.Show();
            }

            public void Close()
            {
                try { _tick.Stop(); _win.Close(); } catch (Exception) { }
            }

            public void Toast(string text)
            {
                _toast.Text = text;
                _toast.Visibility = Visibility.Visible;
                _toastUntil = DateTime.Now.AddSeconds(6);
            }

            void OnTick()
            {
                bool front = Native.RevitInFront();
                if (!UserClosed)
                {
                    if (!front && _win.IsVisible) { _win.Hide(); _hiddenForFocus = true; }
                    else if (front && _hiddenForFocus) { _hiddenForFocus = false; _win.Show(); }
                }
                if (_toast.Visibility == Visibility.Visible && DateTime.Now > _toastUntil) _toast.Visibility = Visibility.Collapsed;
                // the seconds count, "in line" -> "waiting for Revit", thinking -> idle: a fresh snapshot (plain data, short lock)
                if (_view.Agents.Any(a => a.Working || a.State == AgentCursors.AgentState.Thinking || a.State == AgentCursors.AgentState.Paused))
                {
                    try { _view = AgentCursors.Snapshot(); }
                    catch (Exception ex) { Log.Error("agent cursors snapshot: " + ex.Message); }
                    Render();
                    _overlay?.Sync(_view);   // the cursors say the same: "Waiting for Revit 8 s", "Paused by you"
                }
                else if (++_idleTicks % 10 == 0 && (_view.Feed.Count > 0 || _view.Files.Count > 0 || _view.Agents.Any(a => a.LastEnd.HasValue))) Render();   // "3 min ago"
                // a theme picked in MCP Connection (Night / Paper / Auto) or in Revit: the bar follows within seconds
                if (_idleTicks % 4 == 0 && T3Style.BarDark(Log.DataDir, Entry.DarkTheme) != _view.Dark)
                {
                    try { _view = AgentCursors.Snapshot(); }
                    catch (Exception ex) { Log.Error("agent cursors snapshot: " + ex.Message); }
                    Render();
                }
            }

            public void SetView(AgentCursors.View view)
            {
                _view = view;
                Render();
                _overlay?.Sync(view);
            }

            void Theme()
            {
                _p = T3Style.For(_view.Dark);
                _frame.Background = P(_p.Bg, 0xF7);
                _frame.BorderBrush = P(_view.Dark ? EdgeNight : EdgePaper);
                _shadow.Background = P(_p.Bg);
                ((System.Windows.Media.Effects.DropShadowEffect)_shadow.Effect).Opacity = _view.Dark ? 0.5 : 0.16;
                _win.Foreground = P(_p.Text);
                _title.Foreground = P(_p.Text);
                _wordmark.Fill = P(_p.Text);
                _recent.Foreground = _feedMore.Foreground = _filesTitle.Foreground = _filesMore.Foreground = P(_p.Muted);
                _toast.Foreground = P(_p.Muted);
                _paused.Foreground = P(_p.Warn);
                _onModel.Foreground = _follow.Foreground = P(_p.Text);
                if (_themed != _view.Dark)
                {
                    _themed = _view.Dark;
                    ControlTemplate sw = Switch(P(_p.Info), P(_p.Track));
                    _onModel.Template = sw;
                    _follow.Template = sw;
                }
                foreach (Button b in new[] { _close, _pause, _select, _replay, _clear })
                {
                    b.Background = P(_p.Raised);
                    b.Foreground = P(b == _close ? _p.Muted : _p.Text);
                    b.Opacity = b.IsEnabled ? 1 : 0.45;
                }
                if (_view.Paused) { _pause.Background = P(_p.Warn, 0x40); _pause.Foreground = P(_p.Text); }
            }

            void Render()
            {
                _updating = true;
                try
                {
                    _pause.Content = _view.Paused ? T3Style.Resume : T3Style.Pause;
                    _onModel.IsChecked = _view.ShowOnModel;
                    _follow.IsChecked = _view.Follow;
                    _follow.IsEnabled = _view.ShowOnModel;
                    _select.Content = T3Style.SelectLabel(_view.Touched);
                    _select.IsEnabled = _view.Touched > 0;
                    _paused.Visibility = _view.Paused ? Visibility.Visible : Visibility.Collapsed;
                    Theme();

                    _agents.Children.Clear();
                    if (_view.Agents.Count == 0)
                    {
                        var empty = new StackPanel();
                        empty.Children.Add(new TextBlock { Text = T3Style.Empty, FontWeight = FontWeights.SemiBold, Foreground = P(_p.Text) });
                        empty.Children.Add(new TextBlock { Text = T3Style.EmptyHint(Host), TextWrapping = TextWrapping.Wrap, Foreground = P(_p.Muted), Margin = new Thickness(0, 2, 0, 0) });
                        _agents.Children.Add(Card(empty));
                    }
                    foreach (AgentCursors.AgentView a in _view.Agents.Take(T3Style.AgentRows)) _agents.Children.Add(AgentBlock(a));

                    RenderFeed();
                    RenderFiles();
                }
                finally { _updating = false; }
            }

            Border Card(UIElement child) => new Border
            {
                Background = P(_p.Card), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 8), Child = child,
            };

            /// <summary>The agent's avatar on the bar: the same solid dart it moves over the model.</summary>
            UIElement Dart(Color c) => new Path
            {
                Data = Geometry.Parse(T3Style.DartPath), Fill = B(c), Width = 13, Height = 13,
                Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
            };

            static UIElement Dot(SolidColorBrush fill, double size = 6, double right = 6) => new Ellipse
            {
                Width = size, Height = size, Fill = fill, Margin = new Thickness(0, 0, right, 0), VerticalAlignment = VerticalAlignment.Center,
            };

            UIElement AgentBlock(AgentCursors.AgentView a)
            {
                var panel = new StackPanel();
                int secs = Math.Max(0, (int)(DateTime.Now - a.NowStarted).TotalSeconds);
                string statusText;
                uint statusColor;
                bool dot = true;
                switch (a.State)
                {
                    case AgentCursors.AgentState.Working: statusText = $"Working {secs} s"; statusColor = _p.Ok; break;
                    case AgentCursors.AgentState.Blocked: statusText = T3Style.WaitingCaption(Host, secs); statusColor = _p.Warn; break;
                    case AgentCursors.AgentState.Queued:
                    case AgentCursors.AgentState.Paused: statusText = a.Status; statusColor = _p.Warn; break;
                    case AgentCursors.AgentState.Thinking: statusText = T3Style.ThinkingCaption; statusColor = _p.Muted; dot = false; break;
                    default:
                        statusText = a.LastEnd.HasValue ? "Idle · last step " + T3Style.Ago(a.LastEnd.Value) : "Idle"; statusColor = _p.Muted; dot = false; break;
                }
                var row = new DockPanel();
                var status = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                if (dot) status.Children.Add(Dot(P(statusColor)));
                status.Children.Add(new TextBlock { Text = statusText, Foreground = P(dot ? _p.Text2 : _p.Muted), FontSize = 11 });
                DockPanel.SetDock(status, Dock.Right);
                row.Children.Add(status);
                var name = new StackPanel { Orientation = Orientation.Horizontal };
                name.Children.Add(Dart(AgentCursors.C(T3Style.OnCanvas(ToArgb(a.Color), _view.Dark))));
                name.Children.Add(new TextBlock { Text = a.Name, FontWeight = FontWeights.SemiBold, Foreground = P(_p.Text), TextTrimming = TextTrimming.CharacterEllipsis });
                row.Children.Add(name);
                panel.Children.Add(row);
                if (!string.IsNullOrEmpty(a.Goal))
                    panel.Children.Add(new TextBlock { Text = a.Goal, TextWrapping = TextWrapping.Wrap, Foreground = P(_p.Text), Margin = new Thickness(21, 4, 0, 0) });
                // "Step 2 of 4" left, "12 calls · 4 changes" right (counts alone when there is no plan)
                var meta = new DockPanel { Margin = new Thickness(21, 4, 0, 0) };
                var counts = new TextBlock { Text = T3Style.Counts(a.Calls, a.Changes), Foreground = P(_p.Muted), FontSize = 11 };
                if (a.Tasks.Count > 0)
                {
                    DockPanel.SetDock(counts, Dock.Right);
                    meta.Children.Add(counts);
                    meta.Children.Add(new TextBlock { Text = T3Style.StepOf(a.Step, a.Tasks.Count, a.PlanDone), Foreground = P(_p.Muted), FontSize = 11 });
                }
                else meta.Children.Add(counts);
                panel.Children.Add(meta);
                if (a.Tasks.Count > 0)
                {
                    int done = a.PlanDone ? a.Tasks.Count : Math.Max(0, a.Step - 1);
                    var track = new Grid { Height = 3, Margin = new Thickness(21, 5, 0, 4) };
                    track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, done + (a.PlanDone ? 0 : 0.5)), GridUnitType.Star) });
                    track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, a.Tasks.Count - done - (a.PlanDone ? 0 : 0.5)), GridUnitType.Star) });
                    var fill = new Border { Background = B(AgentCursors.C(T3Style.OnCanvas(ToArgb(a.Color), _view.Dark))), CornerRadius = new CornerRadius(1.5) };
                    var rest = new Border { Background = P(_p.Track), CornerRadius = new CornerRadius(1.5) };
                    Grid.SetColumn(rest, 1);
                    track.Children.Add(fill);
                    track.Children.Add(rest);
                    panel.Children.Add(track);
                    for (int i = 0; i < a.Tasks.Count; i++)
                    {
                        bool isDone = a.PlanDone || i + 1 < a.Step, now = !a.PlanDone && i + 1 == a.Step;
                        var task = new TextBlock { Margin = new Thickness(21, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = $"{i + 1}. {a.Tasks[i]}" };
                        task.Inlines.Add(new System.Windows.Documents.Run(T3Style.TaskMark(isDone, now) + "  ")
                        {
                            Foreground = isDone ? P(_p.Ok) : now ? B(AgentCursors.C(T3Style.OnCanvas(ToArgb(a.Color), _view.Dark))) : P(_p.Muted),
                            FontSize = now ? 9 : 12,
                        });
                        task.Inlines.Add(new System.Windows.Documents.Run(a.Tasks[i])
                        {
                            Foreground = now ? P(_p.Text) : P(_p.Muted), FontWeight = now ? FontWeights.SemiBold : FontWeights.Normal,
                        });
                        panel.Children.Add(task);
                    }
                }
                if (a.Working && !string.IsNullOrEmpty(a.Now))
                {
                    // the line of what runs now: the action's dot, the verb muted, the subject; yellow while it waits its turn or for Revit
                    bool waits = a.State == AgentCursors.AgentState.Queued || a.State == AgentCursors.AgentState.Blocked;
                    uint c = waits ? _p.Warn : T3Style.OnCanvas(T3Style.Action(a.NowAction.ToString()), _view.Dark);
                    string head = a.State == AgentCursors.AgentState.Queued
                        ? "In line · " + (a.Behind != null ? "after " + a.Behind : "waiting its turn") + (a.Ahead > 0 ? $", {a.Ahead} more ahead" : "")
                        : a.State == AgentCursors.AgentState.Blocked ? $"Waiting · {Host} is busy (a dialog, an edit mode or a long operation)"
                        : a.NowAction.ToString();
                    var line = new TextBlock { Margin = new Thickness(0, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = head + " · " + a.Now };
                    line.Inlines.Add(new System.Windows.Documents.InlineUIContainer(Dot(P(c), 6, 7)) { BaselineAlignment = BaselineAlignment.Center });
                    line.Inlines.Add(new System.Windows.Documents.Run(head + "  ") { Foreground = P(_p.Muted) });
                    line.Inlines.Add(new System.Windows.Documents.Run(a.Now) { Foreground = P(_p.Text), FontWeight = FontWeights.SemiBold });
                    panel.Children.Add(line);
                }
                return Card(panel);
            }

            static uint ToArgb(Color c) => 0xFF000000u | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

            static string Key(AgentCursors.StepView s) => s == null ? null : s.Agent + "|" + s.Caption + "|" + s.When.Ticks;

            /// <summary>Recent: every step kept (FeedSize); the person's scroll offset stays on the same rows when new ones land on top.</summary>
            void RenderFeed()
            {
                double offset = _feedScroll.VerticalOffset;
                int shift = 0;
                if (_feedTop != null)
                {
                    int at = _view.Feed.FindIndex(x => Key(x) == _feedTop);
                    shift = at > 0 ? at : 0;
                }
                _feedTop = Key(_view.Feed.FirstOrDefault());
                _feed.Children.Clear();
                _feedMore.Text = _view.Feed.Count > 0 ? T3Style.MoreSteps(_view.Feed.Count) : "";
                if (_view.Feed.Count == 0) _feed.Children.Add(new TextBlock { Text = T3Style.NoSteps, Foreground = P(_p.Muted) });
                foreach (AgentCursors.StepView s in _view.Feed) _feed.Children.Add(StepRow(s));
                if (offset <= 0) return;
                _feedScroll.UpdateLayout();
                double add = _feed.Children.OfType<FrameworkElement>().Take(shift).Sum(c => c.ActualHeight + c.Margin.Top + c.Margin.Bottom);
                _feedScroll.ScrollToVerticalOffset(offset + add);
            }

            /// <summary>Files: every model the agents worked in (FilesMax), background ones tagged; FilesShown rows, the rest scroll.</summary>
            void RenderFiles()
            {
                _files.Children.Clear();
                _filesMore.Text = _view.Files.Count > 0 ? T3Style.MoreFiles(_view.Files.Count) : "";
                if (_view.Files.Count == 0) _files.Children.Add(new TextBlock { Text = T3Style.NoFiles, Foreground = P(_p.Muted) });
                foreach (AgentCursors.FileView f in _view.Files)
                {
                    var row = new DockPanel { Height = FileRowH, ToolTip = f.Background ? f.Name + " · " + T3Style.BackgroundTip : f.Name };
                    for (int i = Math.Min(f.Agents.Count, 4) - 1; i >= 0; i--)
                    {
                        var dot = new Ellipse
                        {
                            Width = 7, Height = 7, Fill = B(AgentCursors.C(T3Style.OnCanvas(ToArgb(f.Agents[i]), _view.Dark))),
                            Margin = new Thickness(3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = f.AgentNames[i],
                        };
                        DockPanel.SetDock(dot, Dock.Right);
                        row.Children.Add(dot);
                    }
                    var meta = new TextBlock { Text = T3Style.FileMeta(f.Calls, f.When), FontSize = 11, Foreground = P(_p.Muted), Margin = new Thickness(6, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center };
                    DockPanel.SetDock(meta, Dock.Right);
                    row.Children.Add(meta);
                    var name = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    name.Children.Add(new TextBlock
                    {
                        Text = f.Name, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = f.Background ? 140 : 210, VerticalAlignment = VerticalAlignment.Center,
                        Foreground = P(_p.Text), FontWeight = f.Active ? FontWeights.SemiBold : FontWeights.Normal,
                    });
                    if (f.Background)
                        name.Children.Add(new Border
                        {
                            Background = P(_p.Raised), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0, 5, 1),
                            Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                            Child = new TextBlock { Text = T3Style.BackgroundTag, FontSize = 10, Foreground = P(_p.Muted) },
                        });
                    row.Children.Add(name);
                    _files.Children.Add(row);
                }
            }

            /// <summary>A Recent row: ✓ / ✕ / … mark, the action's dot, the caption; "Claude · 12 s" right; the detail under.</summary>
            UIElement StepRow(AgentCursors.StepView s)
            {
                string state = s.State.ToString();
                var lines = new StackPanel { Margin = new Thickness(0, 1, 0, 5), ToolTip = s.Error ?? s.Caption };
                var top = new DockPanel();
                var right = new TextBlock { Text = s.Agent + " · " + T3Style.AgoShort(s.When), Foreground = P(_p.Muted), FontSize = 11, Margin = new Thickness(6, 0, 0, 0) };
                DockPanel.SetDock(right, Dock.Right);
                top.Children.Add(right);
                var caption = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
                caption.Inlines.Add(new System.Windows.Documents.Run(T3Style.Mark(state) + " ") { Foreground = P(T3Style.MarkColor(state, _p)) });
                caption.Inlines.Add(new System.Windows.Documents.InlineUIContainer(Dot(P(T3Style.OnCanvas(T3Style.Action(s.Action.ToString()), _view.Dark)), 6, 6)) { BaselineAlignment = BaselineAlignment.Center });
                caption.Inlines.Add(new System.Windows.Documents.Run(s.Caption) { Foreground = P(_p.Text) });
                top.Children.Add(caption);
                lines.Children.Add(top);
                string detail = T3Style.Detail(state, s.Changed, s.Seconds, s.Error);
                if (detail.Length > 0)
                    lines.Children.Add(new TextBlock
                    {
                        Text = detail, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(16, 0, 0, 0),
                        Foreground = P(s.State == StepState.Ok ? _p.Muted : T3Style.MarkColor(state, _p)),
                    });
                return lines;
            }
        }

        // ---------------------------------------------------------------- the cursors over Revit

        /// <summary>
        /// The cursors (docs/agent-cursors-ui.md §8): per agent a solid dart in its role colour and one label pill inverse to the
        /// canvas, frames round what a step touched, a trail while it draws a new element. Gestures are WPF animations on this
        /// thread's render loop, each capped at T3Style.MaxFps and over in under a second; the 500 ms tick only changes text and
        /// starts one fade, and stops when no cursor is left. Every size is DIP, so a cursor keeps its screen size at any zoom;
        /// labels get shorter and agents close together group (CursorLayout) when what they work on is small on screen.
        /// </summary>
        sealed class Overlay
        {
            const string Host = "Revit";
            const int ReplayMs = 900, BoxLabelsMax = 4;
            readonly Window _win;
            readonly Canvas _canvas = new Canvas(), _under = new Canvas(), _over = new Canvas();
            readonly Dictionary<string, Pointer> _pointers = new Dictionary<string, Pointer>();
            readonly List<Border> _chips = new List<Border>();
            readonly DispatcherTimer _tick;
            double _scale = 1, _originX, _originY;
            bool _hiddenForFocus, _dark;
            int _nextSlot;

            sealed class Pointer
            {
                public string Agent;
                public Canvas Root;
                public Path Dart;
                public Border Label;
                public TextBlock Name, Mark, Caption;
                public Ellipse Dot;
                public double X, Y;                 // where the tip is going (screen DIP in the overlay)
                public int Slot;
                public uint Role;                    // Paper value; drawn OnCanvas
                public double TargetPx = -1;
                public DateTime Seen, Since;
                public T3Style.CursorState State = T3Style.CursorState.Idle;
                public string Text = "";
                public bool Faded, Leaving;
            }

            public Overlay()
            {
                _win = new Window
                {
                    WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                    ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true, ShowActivated = false,
                    IsHitTestVisible = false, Content = _canvas, Title = "T3Lab Agent Cursors overlay",
                };
                _canvas.Children.Add(_under);   // boxes, trails, pulses
                _canvas.Children.Add(_over);    // cursors and group chips
                _win.SourceInitialized += (s, e) => Native.AddExStyle(_win, Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
                _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                _tick.Tick += (s, e) =>
                {
                    try { OnTick(); }
                    catch (Exception ex) { Log.Error("agent cursors overlay tick: " + ex.Message); }
                };
            }

            static T Capped<T>(T anim) where T : Timeline
            {
                Timeline.SetDesiredFrameRate(anim, T3Style.MaxFps);
                return anim;
            }

            SolidColorBrush Ink(uint paper) => Hex(T3Style.OnCanvas(paper, _dark));

            void Place()
            {
                if (!Native.GetWindowRect(Entry.MainWindow, out Native.RECT r) || r.Right <= r.Left) return;
                _scale = Native.Scale(Entry.MainWindow);
                _originX = r.Left;
                _originY = r.Top;
                _win.Left = r.Left / _scale;
                _win.Top = r.Top / _scale;
                _win.Width = (r.Right - r.Left) / _scale;
                _win.Height = (r.Bottom - r.Top) / _scale;
            }

            double X(double px) => (px - _originX) / _scale;
            double Y(double px) => (px - _originY) / _scale;

            public void Show(Frame f)
            {
                Place();
                if (_dark != f.DarkCanvas)
                {
                    _dark = f.DarkCanvas;
                    foreach (Pointer q in _pointers.Values) Paint(q);
                }
                if (!_win.IsVisible && Native.RevitInFront()) _win.Show();
                Pointer p = PointerFor(f.Agent, ToArgb(f.Color), f.Path.Count > 0 || f.Boxes.Count > 0 || f.Views.Count > 0);
                if (p == null) return;
                _tick.Start();

                double hold = T3Style.BoxHoldS, travel = 0;
                if (f.Path.Count > 0) travel = DrawAlong(p, f.Path);
                hold += travel / 1000.0;
                int labelled = 0;
                foreach (Box b in f.Boxes) AddBox(b, f.Change || b.Deleted, hold, labelled++ < BoxLabelsMax);

                // the cursor goes to the first thing it touched, else into the view
                Box first = f.Boxes.FirstOrDefault(b => !b.Deleted) ?? f.Boxes.FirstOrDefault();
                if (first != null) p.TargetPx = Math.Max(X(first.R) - X(first.L), Y(first.B) - Y(first.T));
                else if (f.Path.Count > 0) p.TargetPx = Extent(f.Path);
                else p.TargetPx = -1;
                if (f.Path.Count == 0)
                {
                    double tx, ty;
                    if (first != null) { tx = X((first.L + first.R) / 2); ty = Y((first.T + first.B) / 2); }
                    else if (f.Views.Count > 0)
                    {
                        Rect v = f.Views[0];
                        tx = X(v.L + (v.R - v.L) * (0.35 + 0.1 * (p.Slot % 3)));
                        ty = Y(v.T + (v.B - v.T) * 0.4);
                    }
                    else { tx = p.X; ty = p.Y; }
                    travel = Glide(p, tx, ty);
                }
                SetText(p, f.Failed ? T3Style.CursorState.Failed : T3Style.CursorState.Done, f.Subject ?? f.Caption, false);
                Pulse(p.X, p.Y, p.Role, travel);   // the "click" where it lands
                Relayout();
            }

            static uint ToArgb(Color c) => 0xFF000000u | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

            double Extent(List<Seg> path)
            {
                var pts = path.SelectMany(s => s.Points).ToList();
                return pts.Count == 0 ? -1 : Math.Max(X(pts.Max(q => q.X)) - X(pts.Min(q => q.X)), Y(pts.Max(q => q.Y)) - Y(pts.Min(q => q.Y)));
            }

            /// <summary>A live state from AgentCursors (working, waiting, paused, failed, done). Working presses: a pulse at the tip.</summary>
            public void SetState(string agent, T3Style.CursorState state, string text)
            {
                if (agent == null || !_pointers.TryGetValue(agent, out Pointer p)) return;
                if (p.State == state && p.Text == (text ?? "")) return;
                bool press = state == T3Style.CursorState.Working && p.State != T3Style.CursorState.Working;
                SetText(p, state, text, true);
                if (press) Pulse(p.X, p.Y, p.Role, 0);
                _tick.Start();
            }

            /// <summary>From the bar's snapshot (500 ms): who waits for Revit, who is in line, who is paused, with live seconds.</summary>
            public void Sync(AgentCursors.View view)
            {
                foreach (AgentCursors.AgentView a in view.Agents)
                {
                    if (!_pointers.ContainsKey(a.Name)) continue;
                    int secs = Math.Max(0, (int)(DateTime.Now - a.NowStarted).TotalSeconds);
                    switch (a.State)
                    {
                        case AgentCursors.AgentState.Blocked: SetState(a.Name, T3Style.CursorState.Waiting, T3Style.WaitingCaption(Host, secs)); break;
                        case AgentCursors.AgentState.Queued: SetState(a.Name, T3Style.CursorState.Waiting, a.Status); break;
                        case AgentCursors.AgentState.Paused: SetState(a.Name, T3Style.CursorState.Paused, T3Style.PausedCaption); break;
                        case AgentCursors.AgentState.Working: SetState(a.Name, T3Style.CursorState.Working, a.Now); break;
                    }
                }
            }

            void SetText(Pointer p, T3Style.CursorState state, string text, bool relayout)
            {
                p.State = state;
                p.Text = text ?? "";
                p.Since = p.Seen = DateTime.Now;
                Paint(p);
                if (p.Faded || p.Root.Opacity < 0.99)
                {
                    p.Faded = false;
                    p.Root.BeginAnimation(UIElement.OpacityProperty, Capped(new DoubleAnimation(1, TimeSpan.FromMilliseconds(200))));
                }
                if (relayout) Relayout();
            }

            /// <summary>Colours and words of a cursor for its state and the canvas (light or dark).</summary>
            void Paint(Pointer p)
            {
                p.Dart.Fill = Ink(p.Role);
                p.Label.Background = Hex(T3Style.PillBg(_dark));
                p.Name.Foreground = Hex(T3Style.PillText(_dark));
                p.Caption.Foreground = Hex(T3Style.PillCaption(_dark));
                string mark = T3Style.LeadMark(p.State);
                uint lead = T3Style.LeadColor(p.State, p.Role, _dark);
                p.Dot.Fill = Hex(lead);
                p.Mark.Foreground = Hex(lead);
                p.Mark.Text = mark == "●" ? "" : mark;
                p.Dot.Visibility = mark == "●" ? Visibility.Visible : Visibility.Collapsed;
                p.Mark.Visibility = mark.Length > 0 && mark != "●" ? Visibility.Visible : Visibility.Collapsed;
                p.Caption.Text = p.State == T3Style.CursorState.Thinking ? T3Style.ThinkingCaption
                    : p.State == T3Style.CursorState.Failed && !p.Text.StartsWith("Failed", StringComparison.Ordinal) ? T3Style.FailedCaption(p.Text)
                    : p.Text;
            }

            void AddBox(Box b, bool strong, double holdS, bool withLabel)
            {
                uint paper = ToArgb(b.Color);
                double l = X(b.L), t = Y(b.T), w = Math.Max(6, X(b.R) - l), h = Math.Max(6, Y(b.B) - t), pad = T3Style.BoxPad;
                var fill = new SolidColorBrush(AgentCursors.C(T3Style.OnCanvas(paper, _dark))) { Opacity = T3Style.BoxFill / 255.0 };
                var rect = new Rectangle
                {
                    Width = w + 2 * pad, Height = h + 2 * pad, Stroke = Ink(paper), StrokeThickness = T3Style.BoxStroke, Fill = fill, RadiusX = 3, RadiusY = 3,
                };
                if (b.Deleted) rect.StrokeDashArray = new DoubleCollection(T3Style.DeleteDash);
                Canvas.SetLeft(rect, l - pad);
                Canvas.SetTop(rect, t - pad);
                _under.Children.Add(rect);
                // the soft highlight: the fill flashes once (8 % → 24 % → 8 %)
                if (strong)
                    fill.BeginAnimation(Brush.OpacityProperty, Capped(new DoubleAnimation(T3Style.BoxFill / 255.0, 0.24, TimeSpan.FromMilliseconds(T3Style.HighlightMs / 2))
                    {
                        AutoReverse = true, BeginTime = TimeSpan.FromMilliseconds(T3Style.GlideMs * 0.6), EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                    }));
                FadeOut(rect, holdS);
                // a label only while the box is big enough on screen (zoomed out: frames alone)
                if (!withLabel || Math.Max(w, h) < T3Style.NameLabelMinPx) return;
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new Ellipse { Width = T3Style.StateDot, Height = T3Style.StateDot, Fill = Ink(paper), Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock
                {
                    Text = T3Style.BoxCaption(b.Action, b.Label), Foreground = Hex(T3Style.PillText(_dark)), FontSize = T3Style.LabelFont,
                    FontFamily = UiFont, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis,
                });
                var chip = new Border
                {
                    Background = Hex(T3Style.PillBg(_dark)), CornerRadius = new CornerRadius(T3Style.LabelH / 2), Height = T3Style.LabelH,
                    Padding = new Thickness(7, 0, 8, 0), Child = row,
                };
                Canvas.SetLeft(chip, l - pad);
                Canvas.SetTop(chip, Math.Max(0, t - pad - T3Style.LabelH - 3));
                _under.Children.Add(chip);
                FadeOut(chip, holdS);
            }

            void FadeOut(UIElement e, double afterS)
            {
                var anim = Capped(new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(600)) { BeginTime = TimeSpan.FromSeconds(afterS) });
                anim.Completed += (s, a) => _under.Children.Remove(e);
                e.BeginAnimation(UIElement.OpacityProperty, anim);
            }

            /// <summary>The press: a thin ring in the role colour that grows and fades at (x, y) after delayMs.</summary>
            void Pulse(double x, double y, uint role, double delayMs)
            {
                double r = T3Style.PulseToPx;
                var ring = new Ellipse
                {
                    Width = 2 * r, Height = 2 * r, Stroke = Ink(role), StrokeThickness = 1.5, Opacity = 0,
                    RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(T3Style.PulseFromPx / r, T3Style.PulseFromPx / r),
                };
                Canvas.SetLeft(ring, x - r);
                Canvas.SetTop(ring, y - r);
                _under.Children.Add(ring);
                var begin = TimeSpan.FromMilliseconds(delayMs);
                var dur = TimeSpan.FromMilliseconds(T3Style.PulseMs);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                var grow = Capped(new DoubleAnimation(T3Style.PulseFromPx / r, 1, dur) { BeginTime = begin, EasingFunction = ease });
                ring.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
                ring.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
                var fade = Capped(new DoubleAnimation(0.9, 0, dur) { BeginTime = begin });
                fade.Completed += (s, a) => _under.Children.Remove(ring);
                ring.BeginAnimation(UIElement.OpacityProperty, fade);
            }

            static readonly FontFamily UiFont = new FontFamily("Segoe UI");

            /// <summary>The agent's cursor: a solid dart (no outline) and one pill label, inverse to the canvas.</summary>
            Pointer PointerFor(string agent, uint role, bool create)
            {
                if (_pointers.TryGetValue(agent, out Pointer p))
                {
                    if (p.Leaving) { p.Leaving = false; p.Root.BeginAnimation(UIElement.OpacityProperty, null); p.Root.Opacity = 1; }
                    p.Role = role;
                    return p;
                }
                if (!create) return null;
                p = new Pointer { Agent = agent, Role = role, Root = new Canvas { IsHitTestVisible = false }, Slot = _nextSlot++, Seen = DateTime.Now, Since = DateTime.Now };
                p.Dart = new Path { Data = Geometry.Parse(T3Style.DartPath) };
                p.Name = new TextBlock { Text = agent, FontSize = T3Style.LabelFont, FontWeight = FontWeights.SemiBold, FontFamily = UiFont, VerticalAlignment = VerticalAlignment.Center };
                p.Dot = new Ellipse { Width = T3Style.StateDot, Height = T3Style.StateDot, Margin = new Thickness(T3Style.CaptionGap, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                p.Mark = new TextBlock { FontSize = T3Style.LabelFont, FontFamily = UiFont, Margin = new Thickness(T3Style.CaptionGap, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                p.Caption = new TextBlock
                {
                    FontSize = T3Style.LabelFont, FontFamily = UiFont, Margin = new Thickness(5, 0, 0, 0), MaxWidth = 260,
                    TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                };
                var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                row.Children.Add(p.Name);
                row.Children.Add(p.Dot);
                row.Children.Add(p.Mark);
                row.Children.Add(p.Caption);
                p.Label = new Border { CornerRadius = new CornerRadius(T3Style.LabelH / 2), Height = T3Style.LabelH, Padding = new Thickness(T3Style.LabelPadX, 0, T3Style.LabelPadX, 0), Child = row };
                p.Root.Children.Add(p.Dart);
                p.Root.Children.Add(p.Label);
                // a new cursor fades in near the view's top left, by slot, and glides from there
                p.X = 60 + (p.Slot % 6) * 18;
                p.Y = 80 + (p.Slot % 6) * 14;
                Canvas.SetLeft(p.Root, p.X);
                Canvas.SetTop(p.Root, p.Y);
                p.Root.Opacity = 0;
                p.Root.BeginAnimation(UIElement.OpacityProperty, Capped(new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))));
                _over.Children.Add(p.Root);
                _pointers[agent] = p;
                Paint(p);
                return p;
            }

            /// <summary>Ease-in-out glide to (x, y); returns its length (ms). A short hop is quicker than a long one.</summary>
            double Glide(Pointer p, double x, double y)
            {
                double dist = Math.Sqrt((x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y));
                if (dist < 0.5) return 0;
                double ms = Math.Max(220, Math.Min(T3Style.GlideMs, 220 + dist * 0.8));
                var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
                var dur = TimeSpan.FromMilliseconds(ms);
                p.Root.BeginAnimation(Canvas.LeftProperty, Capped(new DoubleAnimation(Canvas.GetLeft(p.Root), x, dur) { EasingFunction = ease }));
                p.Root.BeginAnimation(Canvas.TopProperty, Capped(new DoubleAnimation(Canvas.GetTop(p.Root), y, dur) { EasingFunction = ease }));
                p.X = x;
                p.Y = y;
                return ms;
            }

            /// <summary>Hop to each new curve's start, then draw along it while a line grows behind the tip. Returns the duration (ms).</summary>
            double DrawAlong(Pointer p, List<Seg> path)
            {
                var kx = new DoubleAnimationUsingKeyFrames();
                var ky = new DoubleAnimationUsingKeyFrames();
                kx.KeyFrames.Add(new DiscreteDoubleKeyFrame(p.X, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                ky.KeyFrames.Add(new DiscreteDoubleKeyFrame(p.Y, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                double t = 0, x = p.X, y = p.Y;
                var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
                bool firstHop = true;
                foreach (Seg seg in path)
                {
                    Point a = new Point(X(seg.Points[0].X), Y(seg.Points[0].Y));
                    t += firstHop ? T3Style.GlideMs : T3Style.HopMs;
                    firstHop = false;
                    kx.KeyFrames.Add(new EasingDoubleKeyFrame(a.X, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(t)), ease));
                    ky.KeyFrames.Add(new EasingDoubleKeyFrame(a.Y, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(t)), ease));
                    x = a.X;
                    y = a.Y;
                    foreach (Point raw in seg.Points.Skip(1))
                    {
                        var b = new Point(X(raw.X), Y(raw.Y));
                        double ms = Math.Max(60, Math.Min(900, (b - new Point(x, y)).Length / T3Style.DrawPxPerMs));
                        Trail(x, y, b.X, b.Y, t, ms, p.Role);
                        t += ms;
                        kx.KeyFrames.Add(new LinearDoubleKeyFrame(b.X, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(t))));
                        ky.KeyFrames.Add(new LinearDoubleKeyFrame(b.Y, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(t))));
                        x = b.X;
                        y = b.Y;
                    }
                }
                p.Root.BeginAnimation(Canvas.LeftProperty, Capped(kx));
                p.Root.BeginAnimation(Canvas.TopProperty, Capped(ky));
                p.X = x;
                p.Y = y;
                return t;
            }

            void Trail(double x1, double y1, double x2, double y2, double beginMs, double ms, uint role)
            {
                var line = new Line
                {
                    X1 = x1, Y1 = y1, X2 = x1, Y2 = y1, Stroke = Ink(role), StrokeThickness = 2, Opacity = 0.9,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                };
                _under.Children.Add(line);
                var begin = TimeSpan.FromMilliseconds(beginMs);
                var dur = TimeSpan.FromMilliseconds(ms);
                line.BeginAnimation(Line.X2Property, Capped(new DoubleAnimation(x1, x2, dur) { BeginTime = begin, FillBehavior = FillBehavior.HoldEnd }));
                line.BeginAnimation(Line.Y2Property, Capped(new DoubleAnimation(y1, y2, dur) { BeginTime = begin, FillBehavior = FillBehavior.HoldEnd }));
                var fade = Capped(new DoubleAnimation(0.9, 0, TimeSpan.FromMilliseconds(600)) { BeginTime = begin + dur + TimeSpan.FromSeconds(T3Style.BoxHoldS) });
                fade.Completed += (s, a) => _under.Children.Remove(line);
                line.BeginAnimation(UIElement.OpacityProperty, fade);
            }

            // ---------------------------------------------------------------- zoomed out, many agents

            /// <summary>Label width at each length, measured with the label's own fonts.</summary>
            double Measure(Pointer p, CursorLayout.Level level)
            {
                bool full = level == CursorLayout.Level.Full && p.State != T3Style.CursorState.Idle && p.Caption.Text.Length > 0;
                p.Name.Text = level == CursorLayout.Level.Initial ? T3Style.Initial(p.Agent) : p.Agent;
                string mark = T3Style.LeadMark(p.State);
                p.Dot.Visibility = full && mark == "●" ? Visibility.Visible : Visibility.Collapsed;
                p.Mark.Visibility = full && mark.Length > 0 && mark != "●" ? Visibility.Visible : Visibility.Collapsed;
                p.Caption.Visibility = full ? Visibility.Visible : Visibility.Collapsed;
                p.Label.Padding = level == CursorLayout.Level.Initial ? new Thickness(0) : new Thickness(T3Style.LabelPadX, 0, T3Style.LabelPadX, 0);
                p.Label.Width = level == CursorLayout.Level.Initial ? T3Style.LabelH : double.NaN;
                p.Label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                return Math.Ceiling(p.Label.DesiredSize.Width);
            }

            /// <summary>Lengths and places of every label, and the group chips (CursorLayout, the same rules in every host).</summary>
            void Relayout()
            {
                var items = new List<CursorLayout.Item>();
                foreach (Pointer p in _pointers.Values.Where(q => !q.Leaving))
                    items.Add(new CursorLayout.Item
                    {
                        Key = p.Agent, Slot = p.Slot, X = p.X, Y = p.Y, TargetPx = p.TargetPx,
                        FullW = Measure(p, CursorLayout.Level.Full), NameW = Measure(p, CursorLayout.Level.Name),
                    });
                List<CursorLayout.Chip> chips = CursorLayout.Arrange(items, double.IsNaN(_win.Width) ? 0 : _win.Width, double.IsNaN(_win.Height) ? 0 : _win.Height, ChipTextWidth);
                foreach (CursorLayout.Item it in items)
                {
                    Pointer p = _pointers[it.Key];
                    Measure(p, it.Level);
                    Canvas.SetLeft(p.Dart, it.DartDx);
                    Canvas.SetTop(p.Dart, it.DartDy);
                    p.Label.Visibility = it.InChip ? Visibility.Collapsed : Visibility.Visible;
                    Canvas.SetLeft(p.Label, it.LabelX - p.X);
                    Canvas.SetTop(p.Label, it.LabelY - p.Y);
                }
                foreach (Border c in _chips) _over.Children.Remove(c);
                _chips.Clear();
                foreach (CursorLayout.Chip c in chips)
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    foreach (string key in c.Keys)
                        row.Children.Add(new Ellipse { Width = T3Style.StateDot, Height = T3Style.StateDot, Fill = Ink(_pointers[key].Role), Margin = new Thickness(0, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center });
                    row.Children.Add(new TextBlock { Text = c.Text, Margin = new Thickness(4, 0, 0, 0), FontSize = T3Style.LabelFont, FontWeight = FontWeights.SemiBold, FontFamily = UiFont, Foreground = Hex(T3Style.PillText(_dark)), VerticalAlignment = VerticalAlignment.Center });
                    var chip = new Border
                    {
                        Background = Hex(T3Style.PillBg(_dark)), CornerRadius = new CornerRadius(T3Style.LabelH / 2), Height = T3Style.LabelH,
                        Padding = new Thickness(T3Style.LabelPadX, 0, T3Style.LabelPadX, 0), Child = row,
                    };
                    Canvas.SetLeft(chip, c.X);
                    Canvas.SetTop(chip, c.Y);
                    _over.Children.Add(chip);
                    _chips.Add(chip);
                }
            }

            static double ChipTextWidth(string text)
            {
                var tb = new TextBlock { Text = text, FontSize = T3Style.LabelFont, FontWeight = FontWeights.SemiBold, FontFamily = UiFont };
                tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                return tb.DesiredSize.Width;
            }

            /// <summary>Every 500 ms while a cursor is on screen: result → thinking → idle (name only, faded), then it leaves.
            /// Text changes and one fade each; nothing loops. The timer stops when no cursor is left.</summary>
            void OnTick()
            {
                bool front = Native.RevitInFront();
                if (!front && _win.IsVisible) { _win.Hide(); _hiddenForFocus = true; }
                else if (front && _hiddenForFocus) { _hiddenForFocus = false; Place(); _win.Show(); }
                DateTime now = DateTime.Now;
                bool changed = false;
                foreach (Pointer p in _pointers.Values.ToList())
                {
                    double since = (now - p.Since).TotalSeconds, quiet = (now - p.Seen).TotalSeconds;
                    bool busy = p.State == T3Style.CursorState.Working || p.State == T3Style.CursorState.Waiting;
                    if (p.State == T3Style.CursorState.Done && since > T3Style.ResultS)
                    {
                        p.State = quiet < AgentCursors.ThinkS ? T3Style.CursorState.Thinking : T3Style.CursorState.Idle;
                        p.Since = now;
                        Paint(p);
                        changed = true;
                    }
                    else if (p.State == T3Style.CursorState.Thinking && quiet > AgentCursors.ThinkS)
                    {
                        p.State = T3Style.CursorState.Idle;
                        Paint(p);
                        changed = true;
                    }
                    if (!busy && !p.Faded && quiet > T3Style.IdleFadeS && p.State != T3Style.CursorState.Thinking)
                    {
                        p.Faded = true;
                        p.Root.BeginAnimation(UIElement.OpacityProperty, Capped(new DoubleAnimation(T3Style.IdleOpacity, TimeSpan.FromMilliseconds(600))));
                    }
                    if (!busy && !p.Leaving && quiet > T3Style.IdleHideS)
                    {
                        p.Leaving = true;
                        var gone = Capped(new DoubleAnimation(0, TimeSpan.FromMilliseconds(600)));
                        gone.Completed += (s, a) =>
                        {
                            if (!p.Leaving) return;
                            _over.Children.Remove(p.Root);
                            _pointers.Remove(p.Agent);
                            Relayout();
                        };
                        p.Root.BeginAnimation(UIElement.OpacityProperty, gone);
                        changed = true;
                    }
                }
                if (changed) Relayout();
                if (_pointers.Count == 0 && _replay.Count == 0) _tick.Stop();
            }

            readonly Queue<Frame> _replay = new Queue<Frame>();
            DispatcherTimer _replayTick;

            /// <summary>Up to the last 20 frames, one every ReplayMs (as AutoCAD's Replay).</summary>
            public void Replay(List<Frame> frames)
            {
                Clear();
                foreach (Frame f in frames.Skip(Math.Max(0, frames.Count - 20))) _replay.Enqueue(f);
                if (_replayTick == null)
                {
                    _replayTick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ReplayMs) };
                    _replayTick.Tick += (s, e) =>
                    {
                        try
                        {
                            if (_replay.Count == 0) _replayTick.Stop();
                            else Show(_replay.Dequeue());
                        }
                        catch (Exception ex) { Log.Error("agent cursors replay: " + ex.Message); _replayTick.Stop(); }
                    };
                }
                if (_replay.Count > 0) Show(_replay.Dequeue());
                _replayTick.Start();
            }

            public void Clear()
            {
                _replay.Clear();
                _replayTick?.Stop();
                _under.Children.Clear();
                _over.Children.Clear();
                _chips.Clear();
                _pointers.Clear();
                _tick.Stop();
            }

            public void Close()
            {
                try { _tick.Stop(); _replayTick?.Stop(); _win.Close(); } catch (Exception) { }
            }
        }
    }
}
