using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace SoundDesk
{
    internal static class TableSurface
    {
        sealed class ClipboardLines : IMultiValueConverter
        {
            public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
            {
                string first = values[0] as string ?? "";
                string second = values[1] as string;
                return String.IsNullOrEmpty(second) ? first : first + Environment.NewLine + second;
            }

            public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            {
                throw new NotSupportedException();
            }
        }

        static readonly ClipboardLines copyLines = new ClipboardLines();

        internal static void Configure(DataGrid table, bool twoLines)
        {
            table.HeadersVisibility = DataGridHeadersVisibility.Column;
            table.RowHeaderWidth = 0;
            table.RowHeight = twoLines ? 66 : 46;
            table.ColumnHeaderHeight = 40;
            table.AlternationCount = 2;
            table.GridLinesVisibility = DataGridGridLinesVisibility.None;
            table.BorderThickness = new Thickness(0);
            table.Background = Surface.Brush(Surface.Panel);
            table.Foreground = Surface.Brush(Surface.Ink);
            table.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            table.EnableRowVirtualization = true;
            table.UseLayoutRounding = true;

            var header = new Style(typeof(DataGridColumnHeader));
            header.Setters.Add(new Setter(Control.BackgroundProperty, Surface.Brush(Surface.Header)));
            header.Setters.Add(new Setter(Control.ForegroundProperty, Surface.Brush(Surface.Muted)));
            header.Setters.Add(new Setter(Control.FontSizeProperty, 13.0));
            header.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12,0,8,0)));
            header.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            header.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Left));
            table.ColumnHeaderStyle = header;

            var row = new Style(typeof(DataGridRow));
            row.Setters.Add(new Setter(Control.BackgroundProperty, Surface.Brush(Surface.Panel)));
            row.Triggers.Add(BackgroundWhen(ItemsControl.AlternationIndexProperty, 1, Surface.Stripe));
            row.Triggers.Add(BackgroundWhen(UIElement.IsMouseOverProperty, true, Surface.Hover));
            row.Triggers.Add(BackgroundWhen(DataGridRow.IsSelectedProperty, true, Surface.Selected));
            table.RowStyle = row;

            var cell = new Style(typeof(DataGridCell));
            cell.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            cell.Setters.Add(new Setter(Control.ForegroundProperty, Surface.Brush(Surface.Ink)));
            cell.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
            cell.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
            var focused = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
            focused.Setters.Add(new Setter(Control.BorderBrushProperty, Surface.Brush(Surface.Accent)));
            cell.Triggers.Add(focused);
            table.CellStyle = cell;
        }

        static Trigger BackgroundWhen(DependencyProperty property, object value, string color)
        {
            var trigger = new Trigger { Property = property, Value = value };
            trigger.Setters.Add(new Setter(Control.BackgroundProperty, Surface.Brush(color)));
            return trigger;
        }

        internal static DataGridLength Star(double weight = 1)
        {
            return new DataGridLength(weight, DataGridLengthUnitType.Star);
        }

        internal static DataGridTemplateColumn Column(string header, string primary, DataGridLength width,
            double minWidth, string secondary = null, string tooltip = null)
        {
            var lines = new FrameworkElementFactory(typeof(StackPanel));
            lines.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);
            lines.SetValue(FrameworkElement.MarginProperty, new Thickness(11,11,7,0));
            lines.AppendChild(Line(primary, false, tooltip));
            if (secondary != null) lines.AppendChild(Line(secondary, true, tooltip));
            BindingBase clipboard = new Binding(primary);
            if (secondary != null)
            {
                var both = new MultiBinding { Converter = copyLines, Mode = BindingMode.OneWay };
                both.Bindings.Add(new Binding(primary));
                both.Bindings.Add(new Binding(secondary));
                clipboard = both;
            }
            return new DataGridTemplateColumn { Header = header, Width = width, MinWidth = minWidth,
                CellTemplate = new DataTemplate { VisualTree = lines }, ClipboardContentBinding = clipboard,
                SortMemberPath = primary, CanUserSort = false };
        }

        static FrameworkElementFactory Line(string property, bool secondary, string tooltip)
        {
            var line = new FrameworkElementFactory(typeof(TextBlock));
            line.SetBinding(TextBlock.TextProperty, new Binding(property));
            line.SetBinding(FrameworkElement.ToolTipProperty, new Binding(tooltip ?? property));
            line.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            line.SetValue(TextBlock.FontSizeProperty, secondary ? 12.0 : 14.0);
            line.SetValue(TextBlock.ForegroundProperty, Surface.Brush(secondary ? Surface.Muted : Surface.Ink));
            line.SetValue(TextBlock.LineHeightProperty, secondary ? 18.0 : 22.0);
            line.SetValue(TextBlock.LineStackingStrategyProperty, LineStackingStrategy.BlockLineHeight);
            if (secondary)
            {
                line.SetValue(FrameworkElement.MarginProperty, new Thickness(0,2,0,0));
                var style = new Style(typeof(TextBlock));
                var empty = new DataTrigger { Binding = new Binding(property) { TargetNullValue = "" }, Value = "" };
                empty.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed));
                style.Triggers.Add(empty);
                line.SetValue(FrameworkElement.StyleProperty, style);
            }
            return line;
        }
    }
}
