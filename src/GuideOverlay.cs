using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace SoundDesk
{
    internal sealed class GuideOverlay : Canvas
    {
        readonly string[] titles = {
            L.T("选设备，调总音量", "Choose a device"), L.T("单独调软件音量", "Adjust one app"),
            L.T("按设备看全部软件", "Find apps by device"), L.T("查音量什么时候变了", "Track volume changes"),
            L.T("换主题和重看引导", "Choose your preferences")
        };
        readonly string[] descriptions = {
            L.T("先选好扬声器、耳机或麦克风。拖动右侧滑块或直接输入数字，就能调节这台设备的总音量。", "Choose a speaker, headphones or microphone. Drag the slider or enter a percentage to set its volume."),
            L.T("找到想调的软件，拖滑块、输数字或点静音。点开软件名还能看到相关窗口。支持分声道的软件也可以单独调左右声道。", "Use an app’s slider, enter a percentage or select mute. Expand its name to see related windows and any available channel controls."),
            L.T("点设备名称，可以展开或收起使用它的软件。想调哪一项，就点那一行右侧的「去调节」。", "Expand a device to see which apps use it. Select Adjust next to an item to open its volume controls."),
            L.T("连续调音量会合成一条记录，显示从多少调到多少。想看中间的每次变化，先点「开启详细记录」。", "Continuous adjustments appear as one entry with a starting and ending volume. Select Start detailed logging to capture each change separately."),
            L.T("在左下角「设置」里可以切换语言和浅色或深色主题。以后想再看一遍，点「重看新手引导」。", "Open Settings at the bottom of the sidebar to change the display language or theme. Select Replay tour to see these steps again.")
        };

        readonly Func<int, FrameworkElement> showStep;
        readonly Action dismissed;
        readonly Path shade = new Path();
        readonly Polygon pointer = new Polygon { IsHitTestVisible = false };
        readonly Border card, shadow;
        readonly TextBlock title, description, progress;
        readonly Button previous, next;
        FrameworkElement target;
        UIElement returnFocus;
        Rect lastHole;
        Size lastViewport, lastCard;
        int lastStep = -1;
        internal int StepIndex { get; private set; }
        internal bool IsActive { get; private set; }

        internal GuideOverlay(Func<int, FrameworkElement> showStep, Action dismissed)
        {
            this.showStep = showStep;
            this.dismissed = dismissed;
            Visibility = Visibility.Collapsed;
            Background = Brushes.Transparent; // The spotlight remains visible but never passes clicks to volume controls.
            ClipToBounds = true;
            KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetControlTabNavigation(this, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Contained);
            AutomationProperties.SetAutomationId(this, "SoundDeskGuide");
            Surface.Accessible(this, L.T("新手引导", "Guided tour"));

            shade.Fill = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0));
            shade.IsHitTestVisible = false;
            Children.Add(shade);
            var body = new StackPanel();
            title = Surface.Text("", 17, Surface.Ink, FontWeights.SemiBold);
            AutomationProperties.SetLiveSetting(title, AutomationLiveSetting.Polite);
            body.Children.Add(title);
            description = Surface.Label("");
            description.TextWrapping = TextWrapping.Wrap;
            description.TextTrimming = TextTrimming.None;
            description.LineHeight = 22;
            description.Margin = new Thickness(0, 8, 0, 18);
            body.Children.Add(description);

            var actions = Surface.Columns(Surface.Star(), GridLength.Auto, GridLength.Auto, GridLength.Auto);
            progress = Surface.Label("", 13);
            Surface.Put(actions, progress, 0);
            var skip = Surface.Button(L.T("跳过", "Skip"), CloseGuide);
            AutomationProperties.SetAutomationId(skip, "GuideSkip");
            skip.Padding = new Thickness(9, 4, 9, 4);
            skip.BorderThickness = new Thickness(0);
            skip.Background = Brushes.Transparent;
            skip.ToolTip = L.T("跳过引导（Esc）", "Skip tour (Esc)");
            Surface.Put(actions, skip, 1);
            previous = Surface.Button(L.T("上一步", "Back"), () => SetStep(StepIndex - 1));
            AutomationProperties.SetAutomationId(previous, "GuidePrevious");
            previous.Margin = new Thickness(6, 0, 0, 0);
            Surface.Put(actions, previous, 2);
            next = Surface.Button(L.T("下一步", "Next"), Advance);
            AutomationProperties.SetAutomationId(next, "GuideNext");
            next.SetResourceReference(StyleProperty, "PrimaryButton");
            next.Margin = new Thickness(8, 0, 0, 0);
            next.MinWidth = 68;
            Surface.Put(actions, next, 3);
            body.Children.Add(actions);
            // Render the shadow separately so WPF can render text directly to the window.
            shadow = new Border {
                IsHitTestVisible = false, CornerRadius = new CornerRadius(7),
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 14, ShadowDepth = 3, Opacity = .22 }
            };
            shadow.SetResourceReference(Border.BackgroundProperty, "SurfaceFill");
            Children.Add(shadow);
            card = new Border {
                CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1),
                BorderBrush = Surface.Brush(Surface.Divider), Padding = new Thickness(20, 17, 20, 17), Child = body
            };
            card.SetResourceReference(Border.BackgroundProperty, "SurfaceFill");
            pointer.SetResourceReference(Shape.FillProperty, "SurfaceFill");
            Children.Add(card);
            Children.Add(pointer);
        }

        internal void Start()
        {
            if (IsActive) return;
            returnFocus = Keyboard.FocusedElement as UIElement;
            IsActive = true;
            Visibility = Visibility.Visible;
            LayoutUpdated += FollowTarget;
            SetStep(0);
            next.Focus();
        }

        void Advance()
        {
            if (StepIndex == titles.Length - 1) CloseGuide();
            else SetStep(StepIndex + 1);
        }

        void SetStep(int index)
        {
            if (!IsActive || index < 0 || index >= titles.Length) return;
            StepIndex = index;
            title.Text = titles[index];
            description.Text = descriptions[index];
            progress.Text = (index + 1) + " / " + titles.Length;
            Surface.Accessible(title, L.F("第 {0} 步，共 {1} 步。{2}", "Step {0} of {1}. {2}", index + 1, titles.Length, title.Text));
            AutomationProperties.SetHelpText(next, title.Text + L.T("。", ". ") + description.Text);
            previous.Visibility = index == 0 ? Visibility.Collapsed : Visibility.Visible;
            next.Content = index == titles.Length - 1 ? L.T("完成", "Finish") : L.T("下一步", "Next");
            target = showStep(index);
            if (target != null) target.BringIntoView();
            lastStep = -1;
            PositionCard();
            if (!IsKeyboardFocusWithin) next.Focus();
            if (Surface.AllowsMotion(this))
                card.BeginAnimation(OpacityProperty, Surface.Tween(.82, 1, 160));
            if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            {
                var peer = UIElementAutomationPeer.CreatePeerForElement(title);
                if (peer != null) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }
        }

        void CloseGuide()
        {
            if (!IsActive) return;
            IsActive = false;
            LayoutUpdated -= FollowTarget;
            Visibility = Visibility.Collapsed;
            target = null;
            dismissed();
            if (returnFocus != null && returnFocus.IsVisible && returnFocus.IsEnabled) returnFocus.Focus();
            returnFocus = null;
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Key == Key.Escape) CloseGuide();
            else if (e.Key == Key.Left) SetStep(StepIndex - 1);
            else if (e.Key == Key.Right && StepIndex < titles.Length - 1) Advance();
            else if (e.Key != Key.Up && e.Key != Key.Down && e.Key != Key.Right) return;
            e.Handled = true;
        }

        void FollowTarget(object sender, EventArgs e) { PositionCard(); }

        Rect VisibleTarget(Rect viewport)
        {
            if (target == null || !target.IsVisible || target.RenderSize.IsEmpty || FindCommonVisualAncestor(target) == null)
                return Rect.Empty;
            var area = target.TransformToVisual(this).TransformBounds(new Rect(target.RenderSize));
            for (var parent = VisualTreeHelper.GetParent(target) as UIElement; parent != null;
                parent = VisualTreeHelper.GetParent(parent) as UIElement)
            {
                if (parent.ClipToBounds)
                    area.Intersect(parent.TransformToVisual(this).TransformBounds(new Rect(parent.RenderSize)));
                if (area.IsEmpty) return Rect.Empty;
            }
            area.Intersect(viewport);
            if (area.IsEmpty || area.Width < 1 || area.Height < 1) return Rect.Empty;
            area.Inflate(8, 8);
            area.Intersect(viewport);
            return area;
        }

        static double Clamp(double value, double low, double high)
        {
            return Math.Max(low, Math.Min(value, high));
        }

        static readonly Dock[] belowFirst = { Dock.Bottom, Dock.Top, Dock.Right, Dock.Left };
        static readonly Dock[] rightFirst = { Dock.Right, Dock.Left, Dock.Bottom, Dock.Top };

        void PositionCard()
        {
            if (!IsActive || ActualWidth <= 0 || ActualHeight <= 0) return;
            var viewport = new Rect(RenderSize);
            double width = Math.Min(356, Math.Max(1, viewport.Width - 24));
            if (card.Width != width) card.Width = width;
            card.Measure(new Size(width, double.PositiveInfinity));
            var size = card.DesiredSize;
            var hole = VisibleTarget(viewport);
            if (lastStep == StepIndex && lastViewport == RenderSize && lastCard == size && lastHole == hole) return;
            lastStep = StepIndex;
            lastViewport = RenderSize;
            lastCard = size;
            lastHole = hole;

            var mask = new GeometryGroup { FillRule = FillRule.EvenOdd };
            mask.Children.Add(new RectangleGeometry(viewport));
            if (!hole.IsEmpty) mask.Children.Add(new RectangleGeometry(hole, 5, 5));
            mask.Freeze();
            shade.Data = mask;
            var box = new Rect(new Point((viewport.Width - width) / 2, (viewport.Height - size.Height) / 2), size);
            pointer.Visibility = Visibility.Collapsed;
            if (!hole.IsEmpty)
            {
                double minimumOverlap = double.PositiveInfinity;
                Dock bestSide = Dock.Bottom;
                foreach (var side in StepIndex < 2 ? belowFirst : rightFirst)
                {
                    const double gap = 12;
                    double x = hole.Left + (hole.Width - width) / 2;
                    double y = hole.Top + (hole.Height - size.Height) / 2;
                    if (side == Dock.Top) y = hole.Top - size.Height - gap;
                    if (side == Dock.Bottom) y = hole.Bottom + gap;
                    if (side == Dock.Left) x = hole.Left - width - gap;
                    if (side == Dock.Right) x = hole.Right + gap;
                    var candidate = new Rect(new Point(Clamp(x, 12, viewport.Width - width - 12),
                        Clamp(y, 12, viewport.Height - size.Height - 12)), size);
                    var intersection = Rect.Intersect(hole, candidate);
                    double overlap = intersection.IsEmpty ? 0 : intersection.Width * intersection.Height;
                    if (overlap < minimumOverlap)
                    {
                        minimumOverlap = overlap;
                        box = candidate;
                        bestSide = side;
                    }
                    if (overlap == 0) break;
                }
                if (minimumOverlap == 0) PointAt(hole, box, bestSide);
            }
            SetLeft(card, box.Left);
            SetTop(card, box.Top);
            shadow.Width = box.Width;
            shadow.Height = box.Height;
            SetLeft(shadow, box.Left);
            SetTop(shadow, box.Top);
        }

        void PointAt(Rect hole, Rect box, Dock side)
        {
            bool vertical = side == Dock.Top || side == Dock.Bottom;
            double center = vertical ? Clamp(hole.Left + hole.Width / 2, box.Left + 16, box.Right - 16)
                : Clamp(hole.Top + hole.Height / 2, box.Top + 16, box.Bottom - 16);
            double edge = side == Dock.Bottom ? box.Top + 1 : side == Dock.Top ? box.Bottom - 1 :
                side == Dock.Right ? box.Left + 1 : box.Right - 1;
            double tip = edge + (side == Dock.Bottom || side == Dock.Right ? -8 : 8);
            pointer.Points = vertical ? new PointCollection { new Point(center-7, edge), new Point(center, tip), new Point(center+7, edge) }
                : new PointCollection { new Point(edge, center-7), new Point(tip, center), new Point(edge, center+7) };
            pointer.Visibility = Visibility.Visible;
        }
    }
}
