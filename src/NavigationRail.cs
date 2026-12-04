using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SoundDesk
{
    internal sealed class NavigationRail : Grid
    {
        readonly Border indicator;
        readonly TranslateTransform position = new TranslateTransform();
        NavigationButton selected;
        bool move;
        double destination = Double.NaN;

        internal NavigationRail(DockPanel menu)
        {
            ClipToBounds = true;
            var accent = new Border { Width = 3, Height = 18, CornerRadius = new CornerRadius(1.5),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                Background = Surface.Brush(Surface.Accent) };
            indicator = new Border { Name = "NavigationIndicator", CornerRadius = new CornerRadius(5),
                Background = Surface.Brush(Surface.Selected), Child = accent, RenderTransform = position };
            var layer = new Canvas { IsHitTestVisible = false };
            layer.Children.Add(indicator);
            Children.Add(layer);
            Children.Add(menu);
        }

        internal void Select(NavigationButton item)
        {
            if (selected == item) return;
            move = selected != null && IsLoaded;
            selected = item;
            InvalidateArrange();
        }

        protected override Size ArrangeOverride(Size available)
        {
            Size size = base.ArrangeOverride(available);
            if (selected == null || selected.ActualHeight <= 0) return size;
            Point origin = selected.TranslatePoint(new Point(), this);
            Canvas.SetLeft(indicator, origin.X);
            indicator.Width = selected.ActualWidth;
            indicator.Height = selected.ActualHeight;
            if (origin.Y != destination)
            {
                // A rapid second selection starts where the shared indicator is currently painted.
                double from = position.Y;
                bool animate = move && !Double.IsNaN(destination) && Surface.AllowsMotion(this);
                destination = origin.Y;
                position.BeginAnimation(TranslateTransform.YProperty, null);
                position.Y = destination;
                if (animate && from != destination)
                    position.BeginAnimation(TranslateTransform.YProperty, Surface.Tween(from, destination, 260));
            }
            move = false;
            return size;
        }
    }
}
