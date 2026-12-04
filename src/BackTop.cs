using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace SoundDesk
{
    internal sealed class BackTop : Grid
    {
        const double TrackGap = 6;
        readonly Control owner;
        readonly Button button;
        readonly Canvas overlay = new Canvas { ClipToBounds = true };
        readonly DispatcherTimer timer;
        readonly Stopwatch elapsed = new Stopwatch();
        ScrollViewer viewer;
        FrameworkElement presenter, verticalBar;
        double startOffset;

        internal BackTop(ScrollViewer scroll) : this(scroll, scroll, null) { }

        internal BackTop(FrameworkElement content, Control owner, FrameworkElement footer, FrameworkElement trailingStatus = null)
        {
            this.owner = owner;
            Focusable = true;
            KeyboardNavigation.SetIsTabStop(this, false);
            RowDefinitions.Add(new RowDefinition());
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Children.Add(content);

            if (footer != null)
            {
                var status = new DockPanel { VerticalAlignment = VerticalAlignment.Bottom };
                SetRow(status, 1);
                if (trailingStatus != null)
                {
                    DockPanel.SetDock(trailingStatus, Dock.Right);
                    status.Children.Add(trailingStatus);
                }
                status.Children.Add(footer);
                Children.Add(status);
            }

            // Canvas reports zero desired size and only its button receives input.
            button = Surface.Button("", ReturnToTop);
            button.SetResourceReference(StyleProperty, "BackTopButton");
            button.SetResourceReference(TagProperty, SystemParameters.HighContrastKey);
            button.ToolTip = L.T("回到顶部", "Back to top");
            Surface.Accessible(button, button.ToolTip.ToString());
            AutomationProperties.SetAutomationId(button, "BackTop");
            button.Visibility = Visibility.Collapsed;
            Canvas.SetRight(button, TrackGap);
            Canvas.SetBottom(button, TrackGap);
            overlay.Children.Add(button);
            Children.Add(overlay);
            button.PreviewMouseWheel += delegate(object sender, MouseWheelEventArgs args) {
                if (viewer == null) return;
                Cancel();
                var wheel = new MouseWheelEventArgs(args.MouseDevice, args.Timestamp, args.Delta) {
                    RoutedEvent = Mouse.MouseWheelEvent
                };
                viewer.RaiseEvent(wheel);
                args.Handled = wheel.Handled;
            };

            timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
            timer.Tick += delegate {
                double remaining = Math.Max(0, 1 - elapsed.Elapsed.TotalMilliseconds / 200);
                if (remaining == 0 || !Surface.AllowsMotion(this)) Finish();
                else viewer.ScrollToVerticalOffset(startOffset * remaining * remaining * remaining);
            };
            content.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Scrolled), true);
            content.PreviewMouseWheel += delegate { Cancel(); };
            content.PreviewMouseDown += delegate { Cancel(); };
            content.PreviewKeyDown += delegate { Cancel(); };
            content.PreviewTouchDown += delegate { Cancel(); };
            Loaded += delegate {
                SelectViewer(FindViewer());
                UpdateButton();
            };
            Unloaded += delegate {
                Cancel();
                ShowButton(false);
                SelectViewer(null);
            };
        }

        ScrollViewer FindViewer()
        {
            var scroll = owner as ScrollViewer;
            if (scroll != null) return scroll;
            owner.ApplyTemplate();
            return owner.Template == null ? null : owner.Template.FindName("DG_ScrollViewer", owner) as ScrollViewer;
        }

        void SelectViewer(ScrollViewer current)
        {
            viewer = current;
            presenter = verticalBar = null;
            if (viewer == null) return;
            viewer.ApplyTemplate();
            if (viewer.Template == null) return;
            presenter = viewer.Template.FindName("PART_ScrollContentPresenter", viewer) as FrameworkElement;
            verticalBar = viewer.Template.FindName("PART_VerticalScrollBar", viewer) as FrameworkElement;
        }

        void Scrolled(object sender, ScrollChangedEventArgs args)
        {
            if (args.OriginalSource != viewer)
            {
                var current = FindViewer();
                if (args.OriginalSource != current) return;
                Cancel();
                SelectViewer(current);
            }
            UpdateButton();
        }

        void UpdateButton()
        {
            if (viewer == null || viewer.ViewportHeight <= 0)
            {
                Cancel();
                ShowButton(false);
                return;
            }
            if (timer.IsEnabled) return;
            // Virtualized DataGrid offsets may be measured in rows; other pages use DIPs.
            double pixelsPerUnit = (presenter == null ? viewer.ActualHeight : presenter.ActualHeight) / viewer.ViewportHeight;
            double range = viewer.ScrollableHeight * pixelsPerUnit;
            double offset = viewer.VerticalOffset * pixelsPerUnit;
            ShowButton(range > .5 && offset > 0 && offset + .5 >= Math.Min(200,range));
        }

        void ShowButton(bool visible)
        {
            if (visible == (button.Visibility == Visibility.Visible)) return;
            if (visible)
            {
                PositionOverlay();
                overlay.LayoutUpdated += OverlayLayoutUpdated;
                button.Visibility = Visibility.Visible;
            }
            else
            {
                overlay.LayoutUpdated -= OverlayLayoutUpdated;
                if (button.IsKeyboardFocused) Focus();
                button.Visibility = Visibility.Collapsed;
            }
        }

        void OverlayLayoutUpdated(object sender, EventArgs args) { PositionOverlay(); }

        void PositionOverlay()
        {
            if (verticalBar == null || !verticalBar.IsVisible || !overlay.IsVisible) return;
            Point end = verticalBar.TranslatePoint(new Point(0, verticalBar.ActualHeight), overlay);
            double right = overlay.ActualWidth - end.X + TrackGap;
            double bottom = overlay.ActualHeight - end.Y + TrackGap;
            if (Math.Abs(Canvas.GetRight(button) - right) > .01) Canvas.SetRight(button, right);
            if (Math.Abs(Canvas.GetBottom(button) - bottom) > .01) Canvas.SetBottom(button, bottom);
        }

        internal void ReturnToTop()
        {
            if (viewer == null) return;
            Cancel();
            if (!Surface.AllowsMotion(this)) { Finish(); return; }
            startOffset = viewer.VerticalOffset;
            elapsed.Restart();
            timer.Start();
        }

        void Finish()
        {
            Cancel();
            viewer.ScrollToVerticalOffset(0);
            UpdateButton();
        }

        void Cancel()
        {
            timer.Stop();
            elapsed.Reset();
        }
    }
}
