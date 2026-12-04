using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;

namespace SoundDesk
{
    internal sealed class SessionRow : StackPanel
    {
        readonly TextBlock title, subtitle, status, windowHeading;
        readonly Border indicator, iconTile;
        readonly Button expand, mute;
        readonly VolumeLine volume;
        readonly StackPanel channels = new StackPanel(), details = new StackPanel();
        readonly StackPanel windowSection = new StackPanel(), windowTitles = new StackPanel();
        readonly List<VolumeLine> channelControls = new List<VolumeLine>();
        readonly Border header;
        readonly DisclosureMotion disclosure;
        readonly SolidColorBrush rowFill = new SolidColorBrush();
        readonly RotateTransform arrowRotation = new RotateTransform();
        readonly Action<string, Action> write;
        readonly string device, id;
        readonly bool isCapture;
        string iconPath;
        bool muted, pressed, shared, alternate;

        internal static Grid TableGrid()
        {
            return Surface.Columns(Surface.Star(1.20), Surface.Px(82), Surface.Star(1), Surface.Px(53));
        }

        internal SessionRow(string device, SessionInfo session, Action<string, Action> write, Action<string> findSaved, bool isCapture = false)
        {
            this.device = device; id = session.Id; this.write = write;
            this.isCapture = isCapture;
            System.Windows.Automation.AutomationProperties.SetAutomationId(this, session.Id);
            var grid = TableGrid();
            grid.Margin = new Thickness(14, 0, 16, 0);
            grid.MinHeight = 63;
            expand = new Button { BorderThickness = new Thickness(0), Padding = new Thickness(2, 3, 5, 3),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent };
            expand.Click += delegate { Toggle(); };
            var label = Surface.Columns(Surface.Px(17), Surface.Px(40), Surface.Star());
            var arrow = Surface.Icon("chevron", 12, Surface.Muted);
            arrow.RenderTransformOrigin = new Point(.5,.5);
            arrow.RenderTransform = arrowRotation;
            Surface.Put(label, arrow, 0);
            iconTile = Surface.Tile(session.IsSystemSounds ? "speaker" : "window", 32, 18, Surface.Hover, Surface.Muted);
            iconTile.HorizontalAlignment = HorizontalAlignment.Left;
            Surface.Put(label, iconTile, 1);
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            title = Surface.Text("", 14, Surface.Ink, FontWeights.SemiBold);
            subtitle = Surface.Label("", 12);
            info.Children.Add(title);
            info.Children.Add(subtitle);
            Surface.Put(label, info, 2);
            expand.Content = label;
            Surface.Put(grid, expand, 0);
            var state = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            indicator = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Margin = new Thickness(0,0,7,0) };
            state.Children.Add(indicator);
            status = Surface.Label("");
            state.Children.Add(status);
            Surface.Put(grid, state, 1);
            volume = new VolumeLine(L.F("{0} 音量", "{0} volume", session.DisplayName), value => write(L.F("{0} · 应用音量", "{0} · app volume", title.Text), () => AudioEngine.SetSessionVolume(device, id, value)));
            Surface.Put(grid, volume, 2);
            mute = new Button { Width = 32, Height = 32, Padding = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Right };
            mute.Click += delegate
            {
                bool requested = !muted;
                ShowMute(requested);
                write(L.F("{0} · 静音", "{0} · mute", title.Text), () => AudioEngine.SetSessionMute(device, id, requested));
            };
            Surface.Put(grid, mute, 3);
            header = new Border { Background = rowFill, Child = grid };
            header.MouseEnter += delegate { UpdateHeader(); };
            header.MouseLeave += delegate { pressed = false; UpdateHeader(); };
            header.IsKeyboardFocusWithinChanged += delegate { UpdateHeader(); };
            header.PreviewMouseLeftButtonDown += delegate { pressed = true; UpdateHeader(); };
            header.PreviewMouseLeftButtonUp += delegate { pressed = false; UpdateHeader(); };
            header.LostMouseCapture += delegate { pressed = false; UpdateHeader(); };
            header.MouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e)
            {
                var source = e.OriginalSource as DependencyObject;
                while (source != null && source != header)
                {
                    if (source is ButtonBase || source is TextBoxBase || source is Slider) return;
                    source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
                }
                Toggle();
                e.Handled = true;
            };
            Children.Add(header);
            details.Children.Add(channels);
            windowSection.Margin = new Thickness(0,12,0,8);
            windowSection.Visibility = Visibility.Collapsed;
            windowHeading = Surface.Label("");
            windowHeading.TextWrapping = TextWrapping.Wrap;
            windowSection.Children.Add(windowHeading);
            windowSection.Children.Add(windowTitles);
            details.Children.Add(windowSection);
            if (!session.IsSystemSounds && !String.IsNullOrWhiteSpace(session.ProcessName))
            {
                var saved = Surface.Button(L.T("查看默认音量", "View saved volumes"), () => findSaved(session.ProcessName));
                saved.ToolTip = L.F("查看 Windows 为 {0} 记住的音量", "View the volume Windows saved for {0}", session.ProcessName);
                saved.FontSize = 12; saved.HorizontalAlignment = HorizontalAlignment.Left;
                saved.Margin = new Thickness(0,5,0,2); details.Children.Add(saved);
            }
            var detailsHost = new Border { Background = Surface.Brush(Surface.Stripe), Child = details };
            disclosure = new DisclosureMotion(detailsHost,arrowRotation);
            Children.Add(detailsHost);
            Children.Add(new Border { Height = 1, Background = Surface.Brush(Surface.Divider) });
            details.Margin = new Thickness(31, 6, 26, 8);
            Sync(session);
            LabelExpansion();
            UpdateHeader(false);
        }
        internal void SetAlternate(bool value)
        {
            if (alternate == value) return;
            alternate = value;
            UpdateHeader(false);
        }
        void UpdateHeader(bool animate = true)
        {
            string color = pressed ? Surface.Pressed : header.IsMouseOver ? Surface.Hover :
                disclosure.Expanded || header.IsKeyboardFocusWithin ? Surface.Selected : alternate ? Surface.Stripe : Surface.Panel;
            Surface.Transition(rowFill, Surface.Brush(color), 200, animate && Surface.AllowsMotion(this));
        }
        void LabelExpansion()
        {
            string action = disclosure.Expanded ? L.T("收起声道与详情", "Hide channels and details") : L.T("展开声道与详情", "Show channels and details");
            expand.ToolTip = action + " · " + title.Text;
            Surface.Accessible(expand, action + " " + title.Text);
        }
        internal void Reveal()
        {
            if (!disclosure.Expanded) Toggle();
            expand.Focus();
            header.BringIntoView();
        }
        void Toggle()
        {
            disclosure.SetExpanded(!disclosure.Expanded,true);
            LabelExpansion();
            UpdateHeader();
        }
        void ShowMute(bool requested)
        {
            muted = requested;
            mute.Content = Surface.Icon(muted ? "mute" : "speaker", 17, muted ? Surface.Ink : Surface.Muted);
            mute.Background = Surface.Brush(muted ? Surface.Selected : Surface.Panel);
            mute.ToolTip = muted ? L.T("取消静音", "Unmute") : L.T("静音", "Mute");
            Surface.Accessible(mute, title.Text + " " + mute.ToolTip);
        }
        void TryIcon(string path)
        {
            if (iconPath == path) return;
            iconPath = path;
            if (String.IsNullOrEmpty(path) || path.StartsWith(@"\\")) return;
            try
            {
                var root = Path.GetPathRoot(path);
                if (String.IsNullOrWhiteSpace(root) || new DriveInfo(root).DriveType != DriveType.Fixed || !File.Exists(path)) return;
                using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(path))
                {
                    if (icon == null) return;
                    var bitmap = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(24,24));
                    bitmap.Freeze();
                    iconTile.Child = new Image { Width = 22, Height = 22, Source = bitmap };
                    iconTile.Background = Surface.Brush(Surface.Header);
                }
            }
            catch (Exception) { /* Windows may deny access to packaged app icons. Keep the fallback glyph. */ }
        }
        internal void Sync(SessionInfo session)
        {
            title.Text = session.DisplayName;
            shared = session.IsSharedAcrossProcesses;
            string detail = !String.IsNullOrWhiteSpace(session.WindowTitle) ? session.WindowTitle : session.ProcessName;
            if (session.IsSystemSounds) detail = "Windows";
            else if (String.IsNullOrWhiteSpace(detail) || String.Equals(detail, session.DisplayName, StringComparison.OrdinalIgnoreCase))
                detail = "PID " + session.ProcessId;
            if (shared) detail = L.T("多个程序共用", "Shared by multiple apps");
            var values = session.Channels ?? new double[0];
            var channelSummary = ChannelSummary(values);
            subtitle.Text = channelSummary ?? detail;
            subtitle.Foreground = Surface.Brush(channelSummary == null ? Surface.Muted : Surface.Accent);
            string programDetail = shared && session.ProcessId > 0 ?
                detail + " · " + session.ProcessName + " · PID " + session.ProcessId : detail;
            subtitle.ToolTip = channelSummary == null ? programDetail : programDetail + "\n" + channelSummary;
            System.Windows.Automation.AutomationProperties.SetHelpText(expand, (string)subtitle.ToolTip);
            title.ToolTip = shared ? programDetail : session.DisplayName + (session.ProcessId > 0 ? " · PID " + session.ProcessId : "");
            TryIcon(session.ProcessPath);
            status.Text = session.IsActive ? (isCapture ? L.T("录音中", "Recording") : L.T("播放中", "Playing")) : L.T("空闲", "Idle");
            indicator.Background = Surface.Brush(session.IsActive ? "#16B777" : "#929894");
            if (mute.Content == null || muted != session.Muted) ShowMute(session.Muted);
            volume.Sync(session.Volume);
            if (channelControls.Count != values.Length)
            {
                channels.Children.Clear();
                channelControls.Clear();
                for (int i = 0; i < values.Length; i++)
                {
                    int index = i;
                    string name = LiveModel.ChannelName(i, values.Length);
                    var line = Surface.Columns(Surface.Px(L.English ? 98 : 72), Surface.Star());
                    line.Margin = new Thickness(0,3,0,3);
                    Surface.Put(line, Surface.Label(name), 0);
                    var control = new VolumeLine(session.DisplayName + " " + name,
                        value => write(title.Text + " · " + name, () => AudioEngine.SetChannelVolume(device, id, index, value)));
                    Surface.Put(line, control, 1);
                    channelControls.Add(control);
                    channels.Children.Add(line);
                }
                LabelExpansion();
            }
            for (int i = 0; i < values.Length; i++) channelControls[i].Sync(values[i]);
        }
        static string ChannelSummary(double[] values)
        {
            if (values.Length == 0) return null;
            int lowest = 0;
            for (int i = 1; i < values.Length; i++)
                if (values[i] < values[lowest]) lowest = i;
            if (Math.Round(values[lowest], 2) >= 100) return null;
            if (values.Length == 2) return L.F("左 {0} · 右 {1}", "Left {0} · Right {1}", Surface.Percent(values[0]), Surface.Percent(values[1]));
            return L.F("声道 {0} · {1}", "Channel {0} · {1}", lowest + 1, Surface.Percent(values[lowest]));
        }
        internal void ShowWindows(string[] titles)
        {
            int count = titles == null ? 0 : titles.Length;
            if (windowTitles.Children.Count > count)
                windowTitles.Children.RemoveRange(count,windowTitles.Children.Count - count);
            windowSection.Visibility = count > 0 || channelControls.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            windowHeading.Text = count > 0 ? (shared ? L.F("关联程序的窗口（{0}）", "Related app windows ({0})", count) : L.F("应用窗口（{0}）", "App windows ({0})", count)) :
                channelControls.Count == 0 ? L.T("此项不支持分声道调节。", "Separate channel controls are unavailable.") : "";
            for (int i = 0; i < count; i++)
            {
                if (i == windowTitles.Children.Count)
                {
                    var line = Surface.Label("");
                    line.Margin = new Thickness(0,8,0,0);
                    line.TextWrapping = TextWrapping.Wrap;
                    line.TextTrimming = TextTrimming.None;
                    line.LineHeight = 22;
                    windowTitles.Children.Add(line);
                }
                var caption = (TextBlock)windowTitles.Children[i];
                if (caption.Text != titles[i]) caption.Text = titles[i];
            }
        }
    }
}
