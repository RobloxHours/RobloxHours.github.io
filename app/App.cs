// The Roblox Hours window, tray icon and settings.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("Roblox Hours")]
[assembly: AssemblyProduct("Roblox Hours")]
[assembly: AssemblyDescription("Tracks how long you play Roblox on this PC")]
[assembly: AssemblyVersion("1.2.0.0")]

namespace RobloxHours
{
    public class MainWindow : Window
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        readonly Store store;
        readonly bool demo;
        readonly bool dark;
        readonly Brush bg, ink, soft, line, panel, bar, yellow, onYellow, onYellowSoft;
        readonly Style button;
        readonly Dictionary<string, BitmapImage> icons = new Dictionary<string, BitmapImage>();
        Forms.NotifyIcon tray;
        ScrollViewer scroll;
        readonly ScaleTransform zoom = new ScaleTransform(1, 1);
        WindowState beforeFull;
        string view = "home";
        bool quitting, showAll;

        public MainWindow(Store s, bool isDemo)
        {
            store = s;
            demo = isDemo;
            dark = !demo && Convert.ToString(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1)) == "0";
            bg = B(dark ? "#191919" : "#ffffff");
            ink = B(dark ? "#efefef" : "#191919");
            soft = B(dark ? "#a6a6a6" : "#626262");
            line = B(dark ? "#303030" : "#e7e7e7");
            panel = B(dark ? "#262626" : "#f4f4f2");
            bar = B(dark ? "#338ced" : "#257de0");
            yellow = B("#ffd23f");
            onYellow = B("#191919");
            onYellowSoft = B("#4d4214");
            button = (Style)XamlReader.Parse(
                "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Button'>" +
                "<Setter Property='Cursor' Value='Hand'/><Setter Property='FocusVisualStyle' Value='{x:Null}'/><Setter Property='Template'><Setter.Value>" +
                "<ControlTemplate TargetType='Button'><Border x:Name='b' Background='{TemplateBinding Background}' BorderBrush='Transparent' BorderThickness='2' CornerRadius='8' Padding='{TemplateBinding Padding}'>" +
                "<ContentPresenter HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center'/></Border>" +
                "<ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.8'/></Trigger>" +
                "<Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='#338ced'/></Trigger></ControlTemplate.Triggers>" +
                "</ControlTemplate></Setter.Value></Setter></Style>");

            Title = "Roblox Hours";
            Width = 1040; Height = 690; MinWidth = 820; MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = bg;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 14;
            UseLayoutRounding = true;
            using (var ic = System.Drawing.Icon.ExtractAssociatedIcon(Program.ExePath))
                Icon = Imaging.CreateBitmapSourceFromHIcon(ic.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            SourceInitialized += delegate
            {
                int on = dark ? 1 : 0;
                try { DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, 4); } catch (Exception) { }
            };
            Closing += (o, e) =>
            {
                if (quitting || demo || store.Get("tray", "1") == "0" || store.Get("period", "") == "") { Quit(); return; }
                e.Cancel = true;
                Hide();
                if (store.Get("trayTold", "") == "")
                {
                    store.Set("trayTold", "1");
                    Notify("Roblox Hours is still running", "Click it by the clock to open it again. To stop it, press Quit in the bottom right.");
                }
            };
            // Bigger window, bigger everything, so full screen isn't a small island of text.
            SizeChanged += (o, e) =>
            {
                double z = Math.Max(1, Math.Min(2.5, Math.Min(ActualWidth / 1040, ActualHeight / 690)));
                zoom.ScaleX = zoom.ScaleY = z;
            };
            PreviewKeyDown += (o, e) =>
            {
                bool full = WindowStyle == WindowStyle.None;
                if (e.Key != System.Windows.Input.Key.F11 && !(full && e.Key == System.Windows.Input.Key.Escape)) return;
                e.Handled = true;
                if (full) { WindowStyle = WindowStyle.SingleBorderWindow; WindowState = beforeFull; }
                else { beforeFull = WindowState; WindowState = WindowState.Normal; WindowStyle = WindowStyle.None; WindowState = WindowState.Maximized; }
            };
            Draw();
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

        // ---------- helpers ----------
        static Brush B(string hex) { var b = (Brush)new BrushConverter().ConvertFromString(hex); b.Freeze(); return b; }

        TextBlock T(string text, double size, bool bold, Brush color)
        {
            return new TextBlock { Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = color, TextWrapping = TextWrapping.Wrap };
        }
        TextBlock OneLine(TextBlock t) { t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; return t; }
        static FE M<FE>(FE e, double l, double t, double r, double b) where FE : FrameworkElement { e.Margin = new Thickness(l, t, r, b); return e; }
        static StackPanel V(params UIElement[] kids) { var p = new StackPanel(); foreach (var k in kids) p.Children.Add(k); return p; }

        static Grid Columns(double gap, double[] stars, params FrameworkElement[] kids)   // 0 stars = size to content
        {
            var g = new Grid();
            for (int i = 0; i < kids.Length; i++)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = stars[i] == 0 ? GridLength.Auto : new GridLength(stars[i], GridUnitType.Star) });
                if (i > 0) { var m = kids[i].Margin; kids[i].Margin = new Thickness(m.Left + gap, m.Top, m.Right, m.Bottom); }
                Grid.SetColumn(kids[i], i);
                g.Children.Add(kids[i]);
            }
            return g;
        }

        Button Btn(string text, Brush back, Brush fore, Action click)
        {
            var b = new Button { Style = button, Content = text, Background = back, Foreground = fore, FontWeight = FontWeights.SemiBold, Padding = new Thickness(14, 7, 14, 8) };
            b.Click += delegate { click(); };
            return b;
        }

        FrameworkElement Segments(string[] labels, string[] values, string current, Action<string> pick)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < labels.Length; i++)
            {
                string v = values[i];
                bool on = v == current;
                var b = Btn(labels[i], on ? ink : Brushes.Transparent, on ? bg : ink, () => pick(v));
                AutomationProperties.SetName(b, labels[i] + (on ? ", selected" : ""));
                p.Children.Add(b);
            }
            return new Border { Background = panel, CornerRadius = new CornerRadius(10), Child = p, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        }

        public static string Dur(TimeSpan t)
        {
            int m = (int)Math.Floor(t.TotalMinutes);
            if (m < 1) return t > TimeSpan.Zero ? "under 1m" : "0m";
            string h = (m / 60).ToString("N0") + "h";
            return m < 60 ? m + "m" : m % 60 == 0 ? h : h + " " + m % 60 + "m";
        }

        FrameworkElement IconFor(Game g, double size)
        {
            var box = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 6), VerticalAlignment = VerticalAlignment.Center };
            if (g.Icon != "")
            {
                BitmapImage img;
                if (!icons.TryGetValue(g.Icon, out img)) icons[g.Icon] = img = new BitmapImage(new Uri(g.Icon));
                box.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
                return box;
            }
            string[] c = { "#1b64be", "#a8431a", "#00695c", "#7a5200", "#a02f5f", "#006c10", "#553bc0" };
            box.Background = B(c[(int)(Math.Abs(g.Id) % c.Length)]);
            var t = T(g.Name.Substring(0, 1), size * 0.5, true, Brushes.White);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            box.Child = t;
            return box;
        }

        // ---------- screens ----------
        public void Draw()
        {
            double at = scroll == null ? 0 : scroll.VerticalOffset;
            FrameworkElement body = store.Get("period", "") == "" ? Welcome() : view == "settings" ? SettingsView() : Home();
            if (double.IsInfinity(body.MaxWidth)) body.MaxWidth = view == "settings" ? 900 : 1240;
            body.LayoutTransform = zoom;
            scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = M(body, 32, 24, 32, 20), Focusable = false };
            var page = new Grid();
            page.RowDefinitions.Add(new RowDefinition());
            page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var foot = Footer();
            Grid.SetRow(foot, 1);
            page.Children.Add(scroll);
            page.Children.Add(foot);
            Content = page;
            scroll.ScrollToVerticalOffset(at);
        }

        FrameworkElement Footer()
        {
            var all = store.Sessions();
            var note = T(store.Get("period", "") == "" ? "" : demo ? "Shown with sample games."
                : all.Count > 0 ? "Your saved history starts " + all[0].Start.ToLocalTime().ToString("MMMM d, yyyy") + "." : "", 13, false, soft);
            note.VerticalAlignment = VerticalAlignment.Center;
            var quit = Btn("Quit", panel, ink, Quit);
            quit.ToolTip = "Close the app completely. It stops tracking until you open it again.";
            var row = M(Columns(12, new double[] { 1, 0 }, note, quit), 32, 8, 20, 10);
            row.LayoutTransform = zoom;
            return new Border { BorderBrush = line, BorderThickness = new Thickness(0, 1, 0, 0), Child = row };
        }

        FrameworkElement Welcome()
        {
            var shortcut = new CheckBox { Content = "Add Roblox Hours to the Start menu", IsChecked = true, Foreground = ink };
            var auto = new CheckBox { Content = "Start with Windows, so no playtime gets missed", IsChecked = false, Foreground = ink };
            Action<string> choose = v =>
            {
                try
                {
                    if (shortcut.IsChecked == true) Installer.AddShortcut();
                    if (auto.IsChecked == true) SetAutoStart(true);
                }
                catch (Exception ex) { MessageBox.Show(this, "Couldn't finish setting up: " + ex.Message, Title); }
                store.Set("period", v);
                Draw();
            };
            string[] values = { "week", "month", "year", "all" }, names = { "Past week", "Past month", "Past year", "All time" },
                notes = { "The last 7 days", "The last 30 days", "The last 12 months", "Everything together" };
            var cards = new List<FrameworkElement>();
            for (int i = 0; i < values.Length; i++)
            {
                string v = values[i];
                var b = Btn("", i == 0 ? yellow : panel, ink, () => choose(v));
                b.HorizontalContentAlignment = HorizontalAlignment.Left;
                b.Padding = new Thickness(20, 28, 20, 28);
                b.Content = V(T(names[i], 24, true, i == 0 ? onYellow : ink), M(T(notes[i], 14, false, i == 0 ? onYellowSoft : soft), 0, 6, 0, 0));
                AutomationProperties.SetName(b, names[i]);
                cards.Add(b);
            }
            var p = V(
                T("Which Roblox hours do you want to see?", 34, true, ink),
                M(T("Pick one to start. You can switch any time at the top of the app.", 16, false, soft), 0, 8, 0, 28),
                Columns(14, new double[] { 1, 1, 1, 1 }, cards.ToArray()),
                M(shortcut, 0, 28, 0, 10), auto,
                M(T("Roblox only keeps its records for a short time, so your first totals cover just what is still on this PC. Roblox Hours saves everything from now on, and your week, month and year fill in as you play.", 14, false, soft), 0, 28, 0, 0));
            p.MaxWidth = 820;
            p.VerticalAlignment = VerticalAlignment.Center;
            return M(p, 0, 70, 0, 0);
        }

        FrameworkElement Header()
        {
            var name = T("Roblox Hours", 20, true, ink);
            name.VerticalAlignment = VerticalAlignment.Center;
            var logo = new Image { Source = Icon, Width = 30, Height = 30 };
            var gear = view == "settings"
                ? Btn("Back", panel, ink, () => { view = "home"; Draw(); })
                : Btn("Settings", panel, ink, () => { view = "settings"; Draw(); });
            if (view == "settings") return Columns(12, new double[] { 0, 1, 0 }, logo, name, gear);
            return Columns(12, new double[] { 0, 1, 0, 0 }, logo, name,
                Segments(new[] { "Week", "Month", "Year", "All time" }, new[] { "week", "month", "year", "all" }, store.Get("period", "week"),
                    v => { store.Set("period", v); showAll = false; Draw(); }), gear);
        }

        FrameworkElement Home()
        {
            string period = store.Get("period", "week");
            bool allTime = period == "all";
            double before = allTime ? store.Before : 0;
            string word = period == "week" ? "past 7 days" : period == "month" ? "past 30 days" : "past 12 months";
            var st = Stats.For(store, period, DateTime.Now);
            var live = store.Sessions().LastOrDefault(s => s.Live);

            // left: total, stats, chart
            var left = V(T((before > 0 ? "About " : "") + Dur(st.Total + TimeSpan.FromHours(before)), before > 0 ? 46 : 60, true, ink),
                T(!allTime ? "played in the " + word : before > 0 ? "played in your whole Roblox life" : "played since tracking began", 16, false, soft));
            if (allTime)
            {
                left.Children.Add(M(T(before > 0
                    ? Dur(st.Total) + " tracked by this app, plus your estimate of " + Dur(TimeSpan.FromHours(before)) + " from before."
                    : "Roblox doesn't share your lifetime hours. Add an estimate of what you played before this app to see your whole total.", 14, false, ink), 0, 6, 0, 10));
                var add = Btn(before > 0 ? "Change my estimate" : "Add my earlier hours", panel, ink, () => { view = "settings"; Draw(); });
                add.HorizontalAlignment = HorizontalAlignment.Left;
                left.Children.Add(add);
            }
            if (st.Previous.HasValue && st.Previous.Value > TimeSpan.Zero)
            {
                var diff = st.Total - st.Previous.Value;
                left.Children.Add(M(T(Dur(diff.Duration()) + (diff < TimeSpan.Zero ? " less" : " more") + " than the " + word.Replace("past", "previous"), 14, true, ink), 0, 4, 0, 0));
            }
            if (live != null)
                left.Children.Add(M(T("Playing " + store.GameFor(live.Universe).Name + " now, " + Dur(live.End - live.Start) + " so far", 14, true, bar), 0, 8, 0, 0));

            Func<string, string, FrameworkElement> stat = (v, l) => V(T(v, 20, true, ink), T(l, 13, false, soft));
            left.Children.Add(M(Columns(12, new double[] { 1, 1, 1, 1 },
                stat(Dur(st.PerDay), "a day on average"), stat(Dur(st.Longest), "longest session"),
                stat(st.Visits.ToString("N0"), st.Visits == 1 ? "session" : "sessions"), stat(st.Streak + (st.Streak == 1 ? " day" : " days"), "current streak")), 0, 24, 0, 28));
            left.Children.Add(T(allTime ? "Hours tracked over time" : period == "year" ? "Hours each month" : "Hours each day", 16, true, ink));
            left.Children.Add(M(Chart(st.Buckets), 0, 12, 0, 0));

            // right: ranking, number 1 first
            var right = V();
            if (st.Games.Count == 0)
            {
                right.Children.Add(new Border
                {
                    Background = panel, CornerRadius = new CornerRadius(14), Padding = new Thickness(24),
                    Child = V(T("No games yet", 20, true, ink), M(T("Join any Roblox game on this PC and it shows up here within a few seconds.", 14, false, soft), 0, 6, 0, 0))
                });
            }
            else
            {
                var top = st.Games[0];
                var words = V(T("Most played, number 1", 14, true, onYellowSoft), M(T(top.Game.Name, 22, true, onYellow), 0, 2, 0, 4), T(Dur(top.Time) + " over " + Visits(top.Visits), 15, false, onYellow));
                words.VerticalAlignment = VerticalAlignment.Center;
                right.Children.Add(new Border { Background = yellow, CornerRadius = new CornerRadius(14), Padding = new Thickness(18), Child = Columns(18, new double[] { 0, 1 }, IconFor(top.Game, 96), words) });
                int count = showAll ? st.Games.Count : Math.Min(8, st.Games.Count);
                for (int i = 1; i < count; i++) right.Children.Add(M(GameRow(i + 1, st.Games[i], top.Time), 0, 14, 0, 0));
                if (count < st.Games.Count)
                {
                    var more = Btn("Show all " + st.Games.Count + " games", panel, ink, () => { showAll = true; Draw(); });
                    right.Children.Add(M(more, 0, 18, 0, 0));
                }
            }

            return V(Header(), M(Columns(40, new double[] { 1.15, 1 }, left, right), 0, 28, 0, 0));
        }

        static string Visits(int n) { return n + (n == 1 ? " session" : " sessions"); }

        FrameworkElement GameRow(int rank, Row r, TimeSpan max)
        {
            var num = T(rank.ToString(), 15, true, soft);
            num.Width = 22; num.VerticalAlignment = VerticalAlignment.Center;
            var time = T(Dur(r.Time), 14, true, ink);
            var track = new Grid { Height = 6 };
            double share = Math.Max(0.01, r.Time.TotalSeconds / Math.Max(1, max.TotalSeconds));
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, 1 - share), GridUnitType.Star) });
            track.Children.Add(new Border { Background = bar, CornerRadius = new CornerRadius(0, 3, 3, 0) });
            var text = V(Columns(10, new double[] { 1, 0 }, OneLine(T(r.Game.Name, 15, false, ink)), time), M(track, 0, 6, 0, 0));
            text.VerticalAlignment = VerticalAlignment.Center;
            var row = Columns(10, new double[] { 0, 0, 1 }, num, IconFor(r.Game, 44), text);
            row.Background = Brushes.Transparent;
            row.ToolTip = r.Game.Name + (r.Game.Creator != "" ? "\nby " + r.Game.Creator : "") + "\n" + Dur(r.Time) + " over " + Visits(r.Visits);
            return row;
        }

        FrameworkElement Chart(List<Bucket> data)
        {
            const double H = 190;
            double max = data.Max(b => b.Time.TotalHours);
            double[] steps = { 0.25, 0.5, 1, 2, 3, 5, 10, 20, 25, 50, 100, 200, 250 };
            double step = steps.FirstOrDefault(s => s * 4 >= max);
            if (step == 0) step = Math.Ceiling(max / 4);
            int ticks = Math.Max(1, (int)Math.Ceiling(max / step));
            double top = ticks * step;

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(H + 8) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i <= ticks; i++)
            {
                double y = H * i / ticks;
                var rule = new Border { Height = 1, Background = i == 0 ? soft : line, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, y) };
                Grid.SetColumn(rule, 1);
                g.Children.Add(rule);
                double v = i * step;
                var t = T(step < 1 ? (int)Math.Round(v * 60) + "m" : v + "h", 12, false, soft);
                t.VerticalAlignment = VerticalAlignment.Bottom;
                t.Margin = new Thickness(0, 0, 0, Math.Max(0, y - 8));
                g.Children.Add(t);
            }
            var bars = new Grid();
            var labels = new Grid();
            int every = data.Count > 12 ? 7 : 1;
            for (int i = 0; i < data.Count; i++)
            {
                bars.ColumnDefinitions.Add(new ColumnDefinition());
                labels.ColumnDefinitions.Add(new ColumnDefinition());
                var b = data[i];
                double h = b.Time > TimeSpan.Zero ? Math.Max(2, H * b.Time.TotalHours / top) : 0;
                // The whole column is the hover target, not just the bar.
                var hit = new Border
                {
                    Background = Brushes.Transparent, ToolTip = b.Full + "\n" + Dur(b.Time),
                    Child = new Border { Background = bar, Height = h, MaxWidth = 24, CornerRadius = new CornerRadius(Math.Min(4, h), Math.Min(4, h), 0, 0), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(1, 0, 1, 1) }
                };
                AutomationProperties.SetName(hit, b.Full + ", " + Dur(b.Time));
                ToolTipService.SetInitialShowDelay(hit, 0);
                Grid.SetColumn(hit, i);
                bars.Children.Add(hit);
                if ((data.Count - 1 - i) % every != 0) continue;
                var l = OneLine(T(b.Label, 12, false, soft));
                l.TextTrimming = TextTrimming.None;
                l.HorizontalAlignment = every == 1 ? HorizontalAlignment.Center : HorizontalAlignment.Right;
                Grid.SetColumn(l, every == 1 ? i : Math.Max(0, i - 3));
                if (every > 1) Grid.SetColumnSpan(l, Math.Min(4, i + 1));
                labels.Children.Add(l);
            }
            Grid.SetColumn(bars, 1);
            g.Children.Add(bars);
            Grid.SetColumn(labels, 1);
            Grid.SetRow(labels, 1);
            g.Children.Add(M(labels, 0, 6, 0, 0));
            return g;
        }

        FrameworkElement SettingsView()
        {
            var auto = new CheckBox { Content = "Start with Windows", IsChecked = AutoStart(), Foreground = ink };
            auto.Checked += delegate { Try(() => SetAutoStart(true)); };
            auto.Unchecked += delegate { Try(() => SetAutoStart(false)); };
            var keep = new CheckBox { Content = "Keep running by the clock when I close the window", IsChecked = store.Get("tray", "1") != "0", Foreground = ink };
            keep.Checked += delegate { store.Set("tray", "1"); };
            keep.Unchecked += delegate { store.Set("tray", "0"); };
            var limit = Segments(new[] { "Off", "1h", "2h", "3h", "4h", "6h" }, new[] { "0", "1", "2", "3", "4", "6" }, store.Get("limit", "0"),
                v => { store.Set("limit", v); store.Set("limitTold", ""); Draw(); CheckLimit(); });

            var export = Btn("Save as spreadsheet", panel, ink, () =>
            {
                var d = new SaveFileDialog { FileName = "Roblox Hours.csv", Filter = "Spreadsheet (*.csv)|*.csv" };
                if (d.ShowDialog(this) == true) Try(() => store.ExportCsv(d.FileName));
            });
            var clear = Btn("Delete my history", panel, ink, () =>
            {
                if (MessageBox.Show(this, "Delete all the playtime saved on this PC? This can't be undone.", "Delete history", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                    Try(() => { store.ClearHistory(); Draw(); });
            });
            var remove = Btn("Remove from Start menu and startup", panel, ink, () => Try(() =>
            {
                SetAutoStart(false);
                Installer.RemoveShortcut();
                MessageBox.Show(this, "Removed. To finish uninstalling, quit the app and delete this folder:\n\n" + Installer.Dir, Title);
                Draw();
            }));
            foreach (var b in new[] { export, clear, remove }) b.HorizontalAlignment = HorizontalAlignment.Left;

            var p = V(Header(), M(EarlierHours(), 0, 32, 0, 0),
                M(T("Daily reminder", 20, true, ink), 0, 24, 0, 4),
                M(T("Get a notification when you've played this long in one day.", 14, false, soft), 0, 0, 0, 12), limit,
                M(T("Running", 20, true, ink), 0, 32, 0, 12), M(auto, 0, 0, 0, 10), keep,
                M(T("Your data", 20, true, ink), 0, 32, 0, 4),
                M(T("Your history stays on this PC. The app only contacts Roblox, to look up the names and pictures of games you've played.", 14, false, soft), 0, 0, 0, 14),
                M(export, 0, 0, 0, 10), M(clear, 0, 0, 0, 10), remove,
                M(T("Roblox Hours is a fan-made app. It is not made or endorsed by Roblox Corporation.", 13, false, soft), 0, 32, 0, 0));
            return p;
        }

        FrameworkElement EarlierHours()
        {
            Func<string, string, TextBox> box = (id, name) =>
            {
                var b = new TextBox { Text = store.Get(id, ""), Width = 110, Padding = new Thickness(8, 6, 8, 6), FontSize = 15, MaxLength = 9, Background = bg, Foreground = ink, CaretBrush = ink, BorderBrush = soft, HorizontalAlignment = HorizontalAlignment.Left };
                AutomationProperties.SetName(b, name);
                return b;
            };
            var years = box("beforeYears", "Years you had been playing");
            var weekly = box("beforeWeekly", "Hours a week");
            var total = box("beforeTotalBox", "Hours before this app");
            if (store.Before > 0) total.Text = store.Before.ToString("0.##");
            var note = T("", 14, true, ink);
            Func<string, double> read = s => { double v; return double.TryParse(s, out v) && v >= 0 && v <= Store.MaxBefore ? v : -1; };
            TextChangedEventHandler work = delegate
            {
                double y = read(years.Text), w = read(weekly.Text);
                if (y >= 0 && w >= 0) total.Text = Math.Round(Math.Min(y, 100) * 52.18 * Math.Min(w, 168)).ToString("0");
            };
            years.TextChanged += work;
            weekly.TextChanged += work;
            var save = Btn("Save", ink, bg, () =>
            {
                double h = total.Text.Trim() == "" ? 0 : read(total.Text);
                if (h < 0) { note.Text = "Type the hours as a number, like 850."; return; }
                store.Before = h;
                store.Set("beforeYears", years.Text);
                store.Set("beforeWeekly", weekly.Text);
                store.Set("period", "all");
                view = "home";
                scroll.ScrollToTop();
                Draw();
            });
            AutomationProperties.SetName(save, "Save earlier hours");
            save.VerticalAlignment = VerticalAlignment.Bottom;
            var row = new WrapPanel();
            row.Children.Add(M(V(T("Years you'd been playing", 13, false, soft), years), 0, 0, 20, 0));
            row.Children.Add(M(V(T("Hours a week, about", 13, false, soft), weekly), 0, 0, 20, 0));
            row.Children.Add(M(V(T("Total hours before this app", 13, false, soft), total), 0, 0, 16, 0));
            row.Children.Add(save);
            return V(T("Hours before this app", 20, true, ink),
                M(T("Fill in the first two boxes and the total works itself out, or type a total you already know. It's only added to All time.", 14, false, soft), 0, 4, 0, 12), row, M(note, 0, 8, 0, 0));
        }

        void Try(Action a)
        {
            try { a(); } catch (Exception ex) { MessageBox.Show(this, "That didn't work: " + ex.Message, Title); }
        }

        static bool AutoStart()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(Installer.RunName) != null;
        }
        static void SetAutoStart(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (on) k.SetValue(Installer.RunName, "\"" + Installer.CopyExe() + "\" --tray"); else k.DeleteValue(Installer.RunName, false);
        }

        // ---------- background ----------
        public void StartTracking()
        {
            tray = new Forms.NotifyIcon { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Program.ExePath), Text = "Roblox Hours", Visible = true, ContextMenuStrip = new Forms.ContextMenuStrip() };
            tray.ContextMenuStrip.Items.Add("Open Roblox Hours", null, delegate { Reveal(); });
            tray.ContextMenuStrip.Items.Add("Quit", null, delegate { Quit(); });
            tray.MouseClick += (o, e) => { if (e.Button == Forms.MouseButtons.Left) Reveal(); };
            var t = new Thread(delegate()
            {
                while (true)
                {
                    bool changed = false;
                    try { changed = store.Scan(); if (changed) Update(); if (store.LookupGames()) Update(); }
                    catch (Exception ex) { Debug.WriteLine(ex); }   // e.g. disk full: keep tracking, retry next round
                    Thread.Sleep(15000);
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        void Update()
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                CheckLimit();
                if (IsVisible && view == "home" && store.Get("period", "") != "") Draw();
            }));
        }

        void CheckLimit()
        {
            int hours;
            if (demo || !int.TryParse(store.Get("limit", "0"), out hours) || hours <= 0) return;
            string today = DateTime.Today.ToString("yyyyMMdd");
            if (store.Get("limitTold", "") == today) return;
            var played = Stats.On(store.Sessions(), DateTime.Today);
            if (played.TotalHours < hours) return;
            store.Set("limitTold", today);
            Notify("You've played " + Dur(played) + " today", "That's past your " + hours + "h reminder. Good time for a break.");
        }

        void Notify(string title, string text) { if (tray != null) tray.ShowBalloonTip(8000, title, text, Forms.ToolTipIcon.None); }

        public void Reveal()
        {
            Draw();
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        void Quit()
        {
            quitting = true;
            if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
            Application.Current.Shutdown();
        }

        public void SavePicture(string path)
        {
            var root = (FrameworkElement)Content;
            var bmp = new RenderTargetBitmap((int)(root.ActualWidth * 2), (int)(root.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (var dc = back.RenderOpen()) dc.DrawRectangle(bg, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            bmp.Render(back);
            bmp.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var f = File.Create(path)) enc.Save(f);
        }
        public void ShowSettings() { view = "settings"; Draw(); }
    }

    static class Installer
    {
        public static string Dir = Store.DefaultDir, Menu = Environment.GetFolderPath(Environment.SpecialFolder.Programs), RunName = "RobloxHours";
        static string Target { get { return Path.Combine(Dir, "RobloxHours.exe"); } }
        static string Link { get { return Path.Combine(Menu, "Roblox Hours.lnk"); } }

        public static string CopyExe()
        {
            Directory.CreateDirectory(Dir);
            if (!string.Equals(Path.GetFullPath(Program.ExePath), Path.GetFullPath(Target), StringComparison.OrdinalIgnoreCase)) File.Copy(Program.ExePath, Target, true);
            return Target;
        }
        // Opening a newly downloaded version updates the installed copy.
        public static void UpdateCopy()
        {
            try { if (File.Exists(Target)) CopyExe(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        public static void AddShortcut()
        {
            string exe = CopyExe();
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic link = shell.CreateShortcut(Link);
            link.TargetPath = exe;
            link.Description = "See how long you've played Roblox";
            link.Save();
        }
        public static void RemoveShortcut() { if (File.Exists(Link)) File.Delete(Link); }
    }

    static class Program
    {
        public static readonly string ExePath = Assembly.GetExecutingAssembly().Location;

        // Options for development: --data <folder>, --demo <week|month|year>, --shot <png>, --size <w>x<h>, --settings
        [STAThread]
        static void Main(string[] args)
        {
            Func<string, string> opt = n => { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; };
            string data = opt("--data"), shot = opt("--shot"), demo = opt("--demo");
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            bool first;
            using (new Mutex(true, data == null ? "RobloxHours.App" : "RobloxHours.Dev" + data.GetHashCode(), out first))
            using (var wake = new EventWaitHandle(false, EventResetMode.AutoReset, data == null ? "RobloxHours.Show" : "RobloxHours.DevShow" + data.GetHashCode()))
            {
                if (!first) { wake.Set(); return; }   // already running: bring that window up
                if (data == null) Installer.UpdateCopy();
                else { Installer.Dir = Installer.Menu = data; Installer.RunName = "RobloxHours.Dev"; }   // test runs leave the real install alone

                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var store = new Store(data ?? Store.DefaultDir);
                if (demo != null) { store.LoadDemo(); store.Set("period", demo); }
                if (shot != null && demo == null) { store.Scan(); store.LookupGames(); }
                var w = new MainWindow(store, demo != null);
                if (args.Contains("--settings")) w.ShowSettings();

                if (shot != null)
                {
                    w.WindowStartupLocation = WindowStartupLocation.Manual;
                    if (opt("--size") != null) { var wh = opt("--size").Split('x'); w.Width = double.Parse(wh[0]); w.Height = double.Parse(wh[1]); }
                    w.Left = -10000; w.ShowInTaskbar = false; w.ShowActivated = false;
                    w.Show();
                    var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                    wait.Tick += delegate { wait.Stop(); w.SavePicture(shot); app.Shutdown(); };
                    wait.Start();
                }
                else
                {
                    if (demo == null) w.StartTracking();
                    if (!args.Contains("--tray") || store.Get("period", "") == "") w.Show();
                    ThreadPool.RegisterWaitForSingleObject(wake, delegate { w.Dispatcher.BeginInvoke(new Action(w.Reveal)); }, null, -1, false);
                }
                app.Run();
            }
        }
    }
}
