using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace SoundDesk
{
    internal sealed class RefreshFeedback
    {
        static readonly TimeSpan Revolution = TimeSpan.FromMilliseconds(680);
        readonly Button button;
        readonly TextBlock description;
        readonly string operation;
        readonly Stopwatch elapsed = new Stopwatch();
        readonly DispatcherTimer settle = new DispatcherTimer();
        readonly DispatcherTimer timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        RotateTransform rotation;
        TextBlock caption;
        long sequence;
        public long ActiveRead { get; private set; }

        public RefreshFeedback(Button button, TextBlock description, string operation)
        {
            this.button = button;
            this.description = description;
            this.operation = operation;
            settle.Tick += delegate { ShowResult(true); };
            timeout.Tick += delegate { Reset(); };
            button.Unloaded += delegate { Reset(); };
            button.MinWidth = Math.Max(button.MinWidth, 96);
            Reset();
        }

        public bool Begin()
        {
            if (ActiveRead != 0) return false;
            StopTimersAndSpin();
            ActiveRead = ++sequence;
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            var ring = new Grid { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
            ring.Children.Add(new Ellipse { Stroke = Surface.Brush(Surface.Divider), StrokeThickness = 2 });
            var stroke = new Path {
                Width = 18, Height = 18, Data = Geometry.Parse("M9,1 A8,8 0 1 1 1,9"),
                Stroke = Surface.Brush(Surface.Accent), StrokeThickness = 2,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                RenderTransformOrigin = new Point(.5,.5)
            };
            rotation = new RotateTransform();
            stroke.RenderTransform = rotation;
            ring.Children.Add(stroke);
            line.Children.Add(ring);
            caption = Surface.Text(L.T("刷新中", "Refreshing"),14,Surface.Ink,FontWeights.Normal);
            caption.Margin = new Thickness(7,0,0,0);
            line.Children.Add(caption);
            button.Content = line;
            if (Surface.AllowsMotion(button))
                rotation.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,360,Revolution) {
                    RepeatBehavior = RepeatBehavior.Forever
                });
            elapsed.Restart();
            Announce(L.F("正在{0}…", "{0}…", operation));
            return true;
        }

        public void Finish(long request, string result, bool complete = true)
        {
            if (request == 0 || request != ActiveRead) return;
            ActiveRead = 0;
            Announce(result + "  ·  " + DateTime.Now.ToString("HH:mm:ss"));
            var remaining = Revolution - elapsed.Elapsed;
            if (complete && remaining > TimeSpan.Zero && rotation.HasAnimatedProperties)
            {
                // The data and its timestamp are ready. Only the final glyph waits for the first turn.
                caption.Text = L.T("已刷新", "Refreshed");
                settle.Interval = remaining;
                settle.Start();
            }
            else ShowResult(complete);
        }

        void Announce(string text)
        {
            description.Text = text;
            description.Visibility = Visibility.Visible;
            button.ToolTip = operation + " (F5)\n" + text;
            AutomationProperties.SetItemStatus(button,text);
        }

        void StopTimersAndSpin()
        {
            settle.Stop();
            timeout.Stop();
            if (rotation != null) rotation.BeginAnimation(RotateTransform.AngleProperty,null);
            rotation = null;
            caption = null;
            elapsed.Reset();
        }

        void ShowResult(bool complete)
        {
            StopTimersAndSpin();
            button.Content = Surface.IconLabel(complete ? "check" : "refresh", complete ? L.T("已刷新", "Refreshed") : L.T("请检查", "Check status"),
                complete ? Surface.Accent : "#854500");
            timeout.Start();
        }

        void Reset()
        {
            StopTimersAndSpin();
            ActiveRead = 0;
            description.Visibility = Visibility.Collapsed;
            description.Text = String.Empty;
            button.Content = Surface.IconLabel("refresh",L.T("刷新", "Refresh"),Surface.Muted);
            button.ToolTip = operation + " (F5)";
            AutomationProperties.SetItemStatus(button,"");
        }
    }
}
