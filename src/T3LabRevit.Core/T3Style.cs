using System;
using System.Collections.Generic;
using System.Globalization;

namespace T3LabRevit.Core
{
    /// <summary>
    /// How Agent Cursors looks and speaks, the same in T3Lab Revit MCP and T3Lab CAD MCP (same file in both repos, other
    /// namespace), taken from t3lab-revit-api core/agent_cursors.py: the bar's light / dark palettes, action colours, agent
    /// colours, the cursor on the model (dart, label pill, boxes, zoomed-out thresholds, gesture timings) and every word on
    /// the bar. The cursor numbers are mirrored in t3style.rb (SketchUp) and t3lab_agent_bar.py (all five MCPs). Colours are T3 Lattice, the design system of
    /// T3Lab Harness (design/design-system/tokens.css): Light = Paper, Dark = Night, the data colours for actions and agents.
    /// Orange (data-5) marks an external AI app's cursor and nothing else; the brand orange is the logo's signal dot only.
    /// Plain ARGB numbers: each UI (WPF in Revit, WinForms and transients in AutoCAD) makes its own brushes.
    /// </summary>
    internal static class T3Style
    {
        internal sealed class Palette
        {
            public uint Bg, Card, Line, Text, Text2, Muted, Faint, Accent, Ok, Bad, Warn, Info, Track;
            /// <summary>Grey pills on a card: Pause / Select / Replay / Clear, the round close button, the "background" tag.</summary>
            public uint Raised;
        }

        /// <summary>Paper. Accent is the primary ink (buttons), not orange.</summary>
        public static readonly Palette Light = new Palette
        {
            Bg = 0xFFFFFFFF, Card = 0xFFF5F5F5, Line = 0xFFEBEBEB, Text = 0xFF0A0A0A, Text2 = 0xFF52525B, Muted = 0xFF5F5F69,
            Faint = 0xFF7A7A84, Accent = 0xFF0A0A0A, Ok = 0xFF2E9A41, Bad = 0xFFD93A2B, Warn = 0xFFB08F00, Info = 0xFF0B9DB8,
            Track = 0xFFE3E3E3, Raised = 0xFFEBEBEE,
        };

        /// <summary>Night. Accent is the primary ink (buttons), not orange.</summary>
        public static readonly Palette Dark = new Palette
        {
            Bg = 0xFF141416, Card = 0xFF1B1B1E, Line = 0xFF222226, Text = 0xFFECECEF, Text2 = 0xFFA1A1AA, Muted = 0xFF8B8B95,
            Faint = 0xFF6E6E78, Accent = 0xFFF4F4F5, Ok = 0xFF5ACB6A, Bad = 0xFFF0503F, Warn = 0xFFEFD443, Info = 0xFF3FD0E8,
            Track = 0xFF2E2E33, Raised = 0xFF27272B,
        };

        /// <summary>The T3Lab logo's signal orange: the dot before the bar's title, nothing else.</summary>
        public const uint Signal = 0xFFEA680C;

        public static Palette For(bool dark) => dark ? Dark : Light;

        /// <summary>Colour of an action, by its ActionKind name (Read, Create, Modify, Delete, View, File, Code / Command).</summary>
        public static uint Action(string kind)
        {
            switch (kind)
            {
                case "Create": return 0xFF2E9A41;    // data-4 green
                case "Modify": return 0xFF2563EB;    // data-7 blue
                case "Delete": return 0xFFD93A2B;    // data-8 red
                case "View": return 0xFF6E4FD6;      // data-6 violet
                case "File": return 0xFF0B9DB8;      // data-1 cyan
                case "Code":
                case "Command": return 0xFFB08F00;   // data-3 yellow (orange is for external AI apps)
                default: return 0xFF7A7A84;          // Read: neutral
            }
        }

        // ---------------------------------------------------------------- agents

        /// <summary>An AI app outside T3Lab (Claude, ChatGPT, Cursor, ...): T3 Lattice data-5, the external agent of the harness.</summary>
        public const uint External = 0xFFD2681A;
        /// <summary>T3Lab Harness itself: its coordinator cyan (data-1).</summary>
        public const uint Harness = 0xFF0B9DB8;
        /// <summary>An app that sent no name.</summary>
        public const uint Neutral = 0xFF7A7A84;
        /// <summary>A second agent at the same time: blue, violet, magenta, green, yellow (never orange, red or cyan).</summary>
        public static readonly uint[] Spare = { 0xFF2563EB, 0xFF6E4FD6, 0xFFC42B7E, 0xFF2E9A41, 0xFFB08F00 };

        /// <summary>Display name and colour of an AI app from its MCP clientInfo.name: orange for an external app, cyan for
        /// T3Lab Harness, grey for no name. The names are unchanged; the colour is the role, as in the harness.</summary>
        public static string Agent(string clientName, out uint color)
        {
            string key = string.IsNullOrWhiteSpace(clientName) ? "ai" : clientName.Trim();
            string lower = key.ToLowerInvariant();
            color = External;
            if (lower.Contains("t3lab harness") || lower.Contains("t3lab-harness") || lower.Contains("t3lab_harness")) { color = Harness; return "T3Lab Harness"; }
            if (lower.Contains("claude-code") || lower == "claude code") return "Claude Code";
            if (lower.Contains("claude")) return "Claude";
            if (lower.Contains("cursor")) return "Cursor";
            if (lower.Contains("codex") || lower.Contains("openai") || lower.Contains("chatgpt")) return "ChatGPT";
            if (lower.Contains("gemini") || lower.Contains("antigravity")) return "Gemini";
            if (lower.Contains("copilot") || lower.Contains("vscode") || lower.Contains("visual studio")) return "Copilot";
            if (lower.Contains("windsurf") || lower.Contains("cascade")) return "Windsurf";
            if (key == "ai") { color = Neutral; return "AI"; }
            return key.Length > 16 ? key.Substring(0, 16) : key;
        }

        /// <summary>Colour of the n-th extra chat of one app ("Claude Code 2").</summary>
        public static uint Extra(string name, int n) => Spare[(StableHash(name) + n) % Spare.Length];

        /// <summary>The colour a new agent gets: its own (n = 1) unless a live agent has it, else the first free spare, so two
        /// agents at the same time never share a colour (two external apps are not both orange).</summary>
        public static uint Distinct(uint wanted, string name, int n, IEnumerable<uint> used)
        {
            var taken = new HashSet<uint>(used);
            if (n == 1 && !taken.Contains(wanted)) return wanted;
            int start = (StableHash(name) + n) % Spare.Length;
            for (int i = 0; i < Spare.Length; i++)
            {
                uint c = Spare[(start + i) % Spare.Length];
                if (!taken.Contains(c)) return c;
            }
            return Extra(name, n);
        }

        /// <summary>Same number in every run (string.GetHashCode changes per process on .NET 8+).</summary>
        static int StableHash(string s)
        {
            unchecked
            {
                int h = 17;
                foreach (char c in s) h = h * 31 + c;
                return h & 0x7FFFFFFF;
            }
        }

        // ---------------------------------------------------------------- the cursor on the model
        // Approved 2026-12-17 (docs/agent-cursors-ui.md §8): a solid dart 13 × 13 in the agent's role colour, no outline; one
        // label pill in the colour inverse to the canvas (no border, no wash). Every size is screen px at 100 % (WPF DIP,
        // SketchUp draw2d px, AutoCAD: px × drawing units per px), so a cursor never grows or shrinks with the model's zoom.

        /// <summary>The dart (SVG / WPF path markup) and its four points x0,y0 … x3,y3: tip at 0,0.</summary>
        public const string DartPath = "M0,0 L13,5.2 L6.6,6.6 L5.2,13 Z";
        public static readonly double[] Dart = { 0, 0, 13, 5.2, 6.6, 6.6, 5.2, 13 };
        /// <summary>Dart size; label offset from the tip; pill height, side padding, gap name → caption; font px; state dot.</summary>
        public const double DartSize = 13, LabelDx = 14, LabelDy = 12, LabelH = 19, LabelPadX = 9, CaptionGap = 6, LabelFont = 11, StateDot = 6;
        /// <summary>Space between the tip and a label placed left of it or above it.</summary>
        public const double LabelGap = 4;
        /// <summary>Object box: stroke px, fill alpha (~8 %), padding round the element, dash of a deleted box.</summary>
        public const double BoxStroke = 1.5, BoxPad = 4;
        public const byte BoxFill = 0x14;
        public static readonly double[] DeleteDash = { 4, 3 };

        // zoomed out: the cursor keeps its screen size; the label gets shorter when the thing worked on gets small on screen,
        // and agents close together become one group (CursorLayout.cs, the same rules in t3style.rb and t3lab_agent_bar.py)

        /// <summary>The element worked on is at least this many px on screen: name + what it does ("Claude · Create wall").</summary>
        public const double FullLabelMinPx = 48;
        /// <summary>Smaller than FullLabelMinPx but at least this: the name only. Smaller still: the initial only ("C").</summary>
        public const double NameLabelMinPx = 14;
        /// <summary>Two cursor tips closer than this (px) are one group: up to StackMax with full labels stack their labels,
        /// otherwise one chip "3 agents". The darts of a group fan out FanPx apart, so none hides another.</summary>
        public const double ClusterPx = 28, FanPx = 7, StackGap = 3;
        public const int StackMax = 3;
        /// <summary>An initial or a chip that fits nowhere beside its tip looks this many label rows further down / up.</summary>
        public const int ForceRows = 6;

        // gestures: light, on the host's own UI timer, no work when nothing moves

        /// <summary>Glide to a new place (ease-in-out cubic); hop to the next curve; draw speed px/ms along a new element.</summary>
        public const double GlideMs = 650, HopMs = 380, DrawPxPerMs = 0.9;
        /// <summary>Press pulse when a call starts: a ring from PulseFromPx to PulseToPx radius in PulseMs, fading out.</summary>
        public const double PulseMs = 450, PulseFromPx = 3, PulseToPx = 18;
        /// <summary>A created / changed / selected box flashes its fill once (8 % → 24 % → 8 %) in HighlightMs.</summary>
        public const double HighlightMs = 700;
        /// <summary>Boxes stay BoxHoldS; the result shows ResultS, then "Thinking ···"; idle after IdleFadeS fades the cursor to
        /// IdleOpacity (one 600 ms fade, no loop); the cursor leaves after IdleHideS (s, from its last step).</summary>
        public const double BoxHoldS = 3.5, ResultS = 2.5, IdleFadeS = 6, IdleOpacity = 0.45, IdleHideS = 30;
        /// <summary>Animations ask for at most this frame rate (WPF DesiredFrameRate, AutoCAD / SketchUp timer).</summary>
        public const int MaxFps = 30;

        /// <summary>A colour as it shows on the canvas: the Paper value on a light canvas, its Night value on a dark one
        /// (T3 Lattice data-1 … data-8, neutral). Every colour here is stored as its Paper value.</summary>
        public static uint OnCanvas(uint color, bool darkCanvas)
        {
            if (!darkCanvas) return color;
            switch (color | 0xFF000000)
            {
                case 0xFF0B9DB8: return 0xFF3FD0E8;   // data-1 cyan
                case 0xFFC42B7E: return 0xFFE8509E;   // data-2 magenta
                case 0xFFB08F00: return 0xFFEFD443;   // data-3 yellow
                case 0xFF2E9A41: return 0xFF5ACB6A;   // data-4 green
                case 0xFFD2681A: return 0xFFF08A33;   // data-5 orange
                case 0xFF6E4FD6: return 0xFF9D7CF4;   // data-6 violet
                case 0xFF2563EB: return 0xFF4E8EF7;   // data-7 blue
                case 0xFFD93A2B: return 0xFFF0503F;   // data-8 red
                case 0xFF7A7A84: return 0xFF8B8B94;   // neutral
                default: return color;
            }
        }

        /// <summary>The label pill: inverse of the canvas (light pill on a dark model, dark pill on a light one).</summary>
        public static uint PillBg(bool darkCanvas) => darkCanvas ? 0xFFF4F4F5 : 0xFF0A0A0A;
        public static uint PillText(bool darkCanvas) => darkCanvas ? 0xFF0A0A0A : 0xFFECECEF;
        public static uint PillCaption(bool darkCanvas) => darkCanvas ? 0xFF52525B : 0xFFA1A1AA;

        /// <summary>What a cursor's label says (one line): working = role dot + action, thinking, done = ✓ + result, failed =
        /// ✕ + "Failed: …", waiting = yellow dot + "Waiting for Revit 8 s", paused = yellow dot + "Paused by you", idle = name only.</summary>
        internal enum CursorState { Working, Thinking, Done, Failed, Waiting, Paused, Idle }

        /// <summary>The mark before the caption: "●" (a dot, drawn StateDot px), "✓", "✕", or "" (none).</summary>
        public static string LeadMark(CursorState s) =>
            s == CursorState.Done ? "✓" : s == CursorState.Failed ? "✕" : s == CursorState.Working || s == CursorState.Waiting || s == CursorState.Paused ? "●" : "";

        /// <summary>Colour of the lead mark: the role colour while working, ok / err / warn of the canvas's palette.</summary>
        public static uint LeadColor(CursorState s, uint role, bool darkCanvas)
        {
            Palette p = For(darkCanvas);
            switch (s)
            {
                case CursorState.Done: return p.Ok;
                case CursorState.Failed: return p.Bad;
                case CursorState.Waiting:
                case CursorState.Paused: return p.Warn;
                default: return OnCanvas(role, darkCanvas);
            }
        }

        public const string ThinkingCaption = "Thinking ···", PausedCaption = "Paused by you";
        public static string WaitingCaption(string host, int seconds) => $"Waiting for {host} {Math.Max(0, seconds)} s";
        public static string FailedCaption(string error) => "Failed: " + (string.IsNullOrWhiteSpace(error) ? "error" : error.Trim());

        /// <summary>A box's label: "Created · Wall 3450 × 200", "Changed · …", "Deleted".</summary>
        public static string BoxCaption(string action, string subject)
        {
            string verb = action == "Create" ? "Created" : action == "Delete" ? "Deleted" : action == "Read" || action == "View" ? "" : "Changed";
            if (string.IsNullOrEmpty(subject) || action == "Delete") return verb.Length > 0 ? verb : "Selected";
            return verb.Length > 0 ? verb + " · " + subject : subject;
        }

        /// <summary>The initial of a compact label ("Claude" → "C", "T3Lab Harness" → "T").</summary>
        public static string Initial(string name) => string.IsNullOrWhiteSpace(name) ? "?" : name.Trim().Substring(0, 1).ToUpperInvariant();

        /// <summary>A group chip: "3 agents".</summary>
        public static string GroupText(int n) => $"{n} agents";

        /// <summary>Kept for the AutoCAD feed chip and older callers: tag ink on a pastel wash.</summary>
        public const uint TagInk = 0xFF0A0A0A;

        /// <summary>The colour mixed into white: amount 0 = white, 1 = the colour.</summary>
        public static uint Wash(uint color, double amount = 0.2)
        {
            uint Mix(int shift) => (uint)Math.Round(255 + (((color >> shift) & 0xFF) - 255.0) * amount);
            return 0xFF000000 | (Mix(16) << 16) | (Mix(8) << 8) | Mix(0);
        }

        // ---------------------------------------------------------------- the T3Lab wordmark (bar header)

        /// <summary>The T3Lab wordmark (t3lab-designsystem brand/t3lab-wordmark.svg): letters in the text colour, then the signal
        /// dot. View box x 0 … 2716, y -708 … 8; the dot is a circle at (2544, -172), r 172.</summary>
        public const string WordmarkPath = "M420 -688V-591Q420 -586 416.5 -582.5Q413 -579 408 -579H283Q278 -579 278 -574V-12Q278 -7 274.5 -3.5Q271 0 266 0H149Q144 0 140.5 -3.5Q137 -7 137 -12V-574Q137 -579 132 -579H12Q7 -579 3.5 -582.5Q0 -586 0 -591V-688Q0 -693 3.5 -696.5Q7 -700 12 -700H408Q413 -700 416.5 -696.5Q420 -693 420 -688ZM842 -222Q842 -178 838 -147Q830 -75 782.5 -33.5Q735 8 655 8Q572 8 520 -36Q468 -80 464 -153Q461 -180 461 -211Q461 -223 473 -223H590Q602 -223 602 -211Q602 -188 605 -168Q608 -142 621 -127.5Q634 -113 655 -113Q675 -113 688 -127Q701 -141 705 -165Q708 -200 708 -237Q708 -284 703 -311Q699 -334 686.5 -346.5Q674 -359 655 -359Q640 -359 625 -346Q619 -342 617 -342Q613 -342 608 -347L548 -408Q544 -412 544 -417Q544 -421 547 -425L668 -574Q670 -576 669 -578Q668 -580 665 -580H485Q480 -580 476.5 -583.5Q473 -587 473 -592V-688Q473 -693 476.5 -696.5Q480 -700 485 -700H829Q834 -700 837.5 -696.5Q841 -693 841 -688V-588Q841 -580 836 -573L724 -432Q723 -430 723 -428Q723 -426 725 -426Q769 -422 799.5 -386Q830 -350 837 -296Q842 -258 842 -222ZM912 -12V-688Q912 -693 915.5 -696.5Q919 -700 924 -700H1041Q1046 -700 1049.5 -696.5Q1053 -693 1053 -688V-126Q1053 -121 1058 -121H1268Q1273 -121 1276.5 -117.5Q1280 -114 1280 -109V-12Q1280 -7 1276.5 -3.5Q1273 0 1268 0H924Q919 0 915.5 -3.5Q912 -7 912 -12ZM1703 -355V-12Q1703 -7 1699.5 -3.5Q1696 0 1691 0H1574Q1569 0 1565.5 -3.5Q1562 -7 1562 -12V-34Q1562 -37 1560 -38Q1558 -39 1556 -36Q1523 6 1454 8Q1396 8 1353.5 -24Q1311 -56 1311 -146Q1311 -239 1362.5 -274Q1414 -309 1511 -309H1557Q1562 -309 1562 -314V-339Q1562 -366 1547.5 -383.5Q1533 -401 1511 -401Q1494 -401 1482.5 -390.5Q1471 -380 1468 -361Q1467 -349 1455 -349L1335 -350Q1323 -350 1323 -362Q1328 -435 1380 -478.5Q1432 -522 1512 -522Q1597 -522 1650 -476Q1703 -430 1703 -355ZM1562 -158V-205Q1562 -210 1557 -210H1516Q1489 -210 1472.5 -194.5Q1456 -179 1456 -152Q1456 -127 1468.5 -114Q1481 -101 1502 -101Q1525 -101 1543.5 -116.5Q1562 -132 1562 -158ZM2142 -354V-160Q2142 -81 2107 -36.5Q2072 8 2003 8Q1947 8 1913 -30Q1911 -32 1909 -31.5Q1907 -31 1907 -28V-12Q1907 -7 1903.5 -3.5Q1900 0 1895 0H1778Q1773 0 1769.5 -3.5Q1766 -7 1766 -12V-688Q1766 -693 1769.5 -696.5Q1773 -700 1778 -700H1895Q1900 -700 1903.5 -696.5Q1907 -693 1907 -688V-485Q1907 -483 1909 -483Q1913 -483 1917 -488Q1951 -522 2003 -522Q2071 -522 2106.5 -478.5Q2142 -435 2142 -354ZM1954 -401Q1936 -401 1923 -389Q1910 -377 1907 -357V-157Q1910 -137 1923 -125Q1936 -113 1954 -113Q1975 -113 1988 -129Q2001 -145 2001 -170V-344Q2001 -369 1988 -385Q1975 -401 1954 -401Z";
        public const double WordmarkW = 2716, WordmarkTop = -708, WordmarkH = 716, WordmarkDotX = 2544, WordmarkDotY = -172, WordmarkDotR = 172;
        /// <summary>The wordmark's height on the bar's header (px at 100 %).</summary>
        public const double WordmarkPx = 12;

        // ---------------------------------------------------------------- states and words

        /// <summary>Mark of a finished step, by its StepState name (Ok, Refused, Busy, Failed, Running).</summary>
        public static string Mark(string state) =>
            state == "Ok" ? "✓" : state == "Refused" ? "⏸" : state == "Busy" ? "–" : state == "Failed" ? "✕" : "…";

        public static uint MarkColor(string state, Palette p) =>
            state == "Ok" ? p.Ok : state == "Refused" || state == "Busy" ? p.Warn : state == "Failed" ? p.Bad : p.Muted;

        /// <summary>A plan task: ✓ done, ● now (a small dot in the agent's colour), ○ to do.</summary>
        public static string TaskMark(bool done, bool now) => done ? "✓" : now ? "●" : "○";

        /// <summary>Title = the window's (and AutoCAD palette's) caption; Heading = the words after the T3Lab wordmark on the Revit bar, which has no caption.</summary>
        public const string Title = "Agent Cursors", Heading = "Agent Cursors", Recent = "Recent", Empty = "Waiting for an AI app", Thinking = "Waiting for the agent";
        public const string Pause = "Pause", Resume = "Resume", Select = "Select", Replay = "Replay", Clear = "Clear", Follow = "Follow";
        public const string PausedNote = "Paused: AI changes are refused until you press Resume. Read-only tools still run.";
        public const string PauseTip = "Pause AI changes: tools that change the model or write files are refused until you press Resume";
        public const string ReplayTip = "Show the AI's last changes again, one by one, with its cursor";
        public const string ClearTip = "Forget the list, the goals and the changed items";
        public const string CloseTip = "Hide the bar (Agent Cursors stays on; the ribbon button shows it again)";
        /// <summary>The bar keeps FeedSize steps and FilesMax files; FeedShown / FilesShown rows show, the rest scroll
        /// (t3lab-revit-api 2026-12-02: every file listed, earlier steps a scroll away). Same numbers in t3style.rb (SketchUp).</summary>
        public const int FeedSize = 30, FeedShown = 6, FilesMax = 30, FilesShown = 5, AgentRows = 3;
        public const string FilesTitle = "Files", NoFiles = "No file yet.", NoSteps = "Nothing yet.", BackgroundTag = "background";
        public const string BackgroundTip = "Open in the background: no window, the user does not see it";

        /// <summary>The count at the right of Recent / Files (the lists scroll; the scroll bar says there is more).</summary>
        public static string MoreSteps(int n) => $"{n} steps";
        public static string MoreFiles(int n) => n.ToString(CultureInfo.InvariantCulture);

        /// <summary>A FILES row's right side: "3 calls · 12 s".</summary>
        public static string FileMeta(int calls, DateTime when) => $"{calls} calls · {AgoShort(when)}";

        static string _barTheme = "auto";
        static DateTime _barThemeRead = DateTime.MinValue;

        /// <summary>
        /// The Agent Cursors bar's theme: what MCP Connection saved (settings.json "theme" in the data folder: night or paper
        /// win), else (auto, no file) the app's own. Read at most every 2 s, so the bar follows a pick within seconds.
        /// </summary>
        public static bool BarDark(string dataDir, bool appDark)
        {
            if ((DateTime.UtcNow - _barThemeRead).TotalSeconds >= 2)
            {
                _barThemeRead = DateTime.UtcNow;
                try
                {
                    string path = System.IO.Path.Combine(dataDir, "settings.json");
                    var m = System.IO.File.Exists(path)
                        ? System.Text.RegularExpressions.Regex.Match(System.IO.File.ReadAllText(path), "\"theme\"\\s*:\\s*\"(auto|night|paper)\"")
                        : null;
                    _barTheme = m != null && m.Success ? m.Groups[1].Value : "auto";
                }
                catch (Exception) { _barTheme = "auto"; }   // a file being written: keep to the app's theme this once
            }
            return _barTheme == "night" || (_barTheme != "paper" && appDark);
        }

        /// <summary>The add-in writes the app's theme here (dark / light) for MCP Connection and the Agent Bar, whose theme Auto
        /// follows it; it removes the file when the app closes (no app: they draw Night).</summary>
        public static void WriteHostTheme(string dataDir, bool? dark)
        {
            try
            {
                string path = System.IO.Path.Combine(dataDir, "host_theme");
                if (dark == null)
                {
                    if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                    return;
                }
                System.IO.Directory.CreateDirectory(dataDir);
                System.IO.File.WriteAllText(path, dark.Value ? "dark" : "light");
            }
            catch (Exception)
            {
                // the look of two windows: never worth an error in the app
            }
        }

        public static string EmptyHint(string host) =>
            $"When Claude, ChatGPT, Cursor or another AI app works in {host} through T3Lab MCP, each step shows here.";

        /// <summary>"Show on model" (Revit) / "Show on drawing" (AutoCAD).</summary>
        public static string ShowOn(string place) => "Show on " + place;

        public static string ShowOnTip(string place) => $"Move a cursor per AI app over the {place} and frame what it creates, changes and deletes";
        public static string FollowTip(string host) => $"Zoom {host} to what the AI changes";
        public static string SelectTip(string items) => $"Select every {items} the AI created or changed here, and zoom to them";
        public static string SelectLabel(int touched) => touched > 0 ? $"{Select} {touched}" : Select;

        public static string Counts(int calls, int changes) => $"{calls} calls · {changes} changes";
        public static string StepOf(int step, int tasks, bool done) => done ? "Done" : $"Step {Math.Max(1, step)} of {tasks}";

        /// <summary>The second line of a feed row: "3 changed · 1.2 s", or the error.</summary>
        public static string Detail(string state, int changed, double seconds, string error) =>
            state == "Ok" ? (changed > 0 ? $"{changed} changed · " : "") + seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s" : error ?? "";

        /// <summary>"now", "12 s ago", "3 min ago", "14:05".</summary>
        public static string Ago(DateTime when)
        {
            double s = (DateTime.Now - when).TotalSeconds;
            if (s < 5) return "now";
            if (s < 60) return (int)s + " s ago";
            if (s < 3600) return (int)(s / 60) + " min ago";
            return when.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        /// <summary>The bar's first line: "2 agents", with the state of them all (Paused, Working, Waiting, Thinking, Idle).</summary>
        public static string AgentsSummary(int n) => n == 1 ? "1 agent" : $"{n} agents";

        public static string Overall(bool paused, bool working, bool waiting, bool thinking) =>
            paused ? "Paused" : working ? "Working" : waiting ? "Waiting" : thinking ? "Thinking" : "Idle";

        /// <summary>The time column of RECENT: "now", "18 s", "3 min", "14:05".</summary>
        public static string AgoShort(DateTime when) => Ago(when).Replace(" ago", "");

        /// <summary>The thinking dots: three, still (no animation loop while an agent waits for its model).</summary>
        public static string Dots() => "···";
    }
}
