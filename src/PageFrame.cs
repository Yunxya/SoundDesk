using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SoundDesk
{
    // Keep navigation and the page edges still; only the previous page dissolves.
    // A VisualBrush retains its drawing without a second interactive control tree
    // or a synchronous screen-sized bitmap capture on the UI thread.
    internal sealed class PageFrame : Grid
    {
        readonly ContentControl presenter = new ContentControl {
            HorizontalContentAlignment=HorizontalAlignment.Stretch, VerticalContentAlignment=VerticalAlignment.Stretch
        };
        readonly Rectangle previousDrawing = new Rectangle();
        readonly Border previousLayer;
        internal FrameworkElement Current { get { return presenter.Content as FrameworkElement; } }

        internal PageFrame()
        {
            ClipToBounds = true;
            Children.Add(presenter);
            previousLayer = new Border { Name="PreviousPageLayer", Child=previousDrawing,
                Background=Surface.Brush(Surface.Canvas), IsHitTestVisible=false, Focusable=false, Visibility=Visibility.Collapsed };
            Children.Add(previousLayer);
            Unloaded += delegate { ClearPrevious(); };
        }

        internal void Show(FrameworkElement next)
        {
            var previous = Current;
            if (previous == next) return;
            var active = previousDrawing.Fill as VisualBrush;
            bool animate = previous != null && IsVisible && Surface.AllowsMotion(this) &&
                previous.ActualWidth>0 && previous.ActualHeight>0;
            if (!animate || (active != null && active.Visual == next))
                ClearPrevious();
            else if (active == null)
            {
                var drawing = new VisualBrush(previous) { AutoLayoutContent=false, ViewboxUnits=BrushMappingMode.Absolute,
                    Viewbox=new Rect(previous.RenderSize), Stretch=Stretch.Fill };
                previousDrawing.Fill=drawing;
                previousLayer.Visibility=Visibility.Visible;
                var fade=Surface.Tween(1,0,160);
                fade.Completed += delegate { if (previousDrawing.Fill==drawing) ClearPrevious(); };
                previousLayer.BeginAnimation(OpacityProperty,fade);
            }
            // During a rapid sequence keep the existing dissolve at its current
            // opacity instead of flashing the previous page back at full strength.
            presenter.Content=next;
        }

        void ClearPrevious()
        {
            previousLayer.Visibility=Visibility.Collapsed;
            previousLayer.BeginAnimation(OpacityProperty,null);
            previousDrawing.Fill=null;
        }
    }
}
