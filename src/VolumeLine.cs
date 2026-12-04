using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SoundDesk
{
    // Windows may report fractional values. Mouse and arrow-key steps snap to integers;
    // the adjacent field keeps full input precision and commits only on Enter or blur.
    internal sealed class VolumeLine : Grid
    {
        readonly Slider slider;
        readonly TextBox number;
        readonly Border field;
        readonly DispatcherTimer settle;
        readonly Action<double> write;
        readonly string inputHint;
        bool updating, editing, dragging;
        double latest;

        internal VolumeLine(string name, Action<double> write)
        {
            this.write = write;
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition { Width = Surface.Px(90) });
            slider = new Slider { ToolTip = name, Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10,
                IsMoveToPointEnabled = true, IsSnapToTickEnabled = true, TickFrequency = 1 };
            Surface.Accessible(slider, name);
            Surface.Put(this, slider, 0);
            inputHint = L.F("{0}，可输入 0 到 100 的数值，按 Enter 应用。", "{0}. Enter a number from 0 to 100 and press Enter to apply.", name);
            field = new Border { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            field.SetResourceReference(StyleProperty, "PercentField");
            var content = Surface.Columns(Surface.Star(), Surface.Px(19));
            field.Child = content;
            number = new TextBox { Text = "0", FontSize = 14, TextAlignment = TextAlignment.Right,
                VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(2, 0, 2, 0),
                BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                MinHeight = 28, ToolTip = inputHint };
            Surface.Accessible(number, L.F("{0}百分比", "{0} percent", name));
            Surface.Put(content, number, 0);
            var unit = Surface.Label("%", 12);
            unit.HorizontalAlignment = HorizontalAlignment.Center;
            unit.IsHitTestVisible = false;
            Surface.Put(content, unit, 1);
            var steps = new UniformGrid { Columns = 1, Rows = 2 };
            steps.Children.Add(StepButton(name, 1));
            steps.Children.Add(StepButton(name, -1));
            var stepBorder = new Border { BorderThickness = new Thickness(1,0,0,0), BorderBrush = Surface.Brush("#E7E7E7"),
                Child = steps, Visibility = Visibility.Hidden };
            Surface.Put(content, stepBorder, 1);
            Action showSteps = delegate
            {
                bool show = field.IsMouseOver || field.IsKeyboardFocusWithin;
                stepBorder.Visibility = show ? Visibility.Visible : Visibility.Hidden;
                unit.Visibility = show ? Visibility.Hidden : Visibility.Visible;
            };
            field.MouseEnter += delegate { showSteps(); };
            field.MouseLeave += delegate { showSteps(); };
            field.IsKeyboardFocusWithinChanged += delegate { showSteps(); };
            Surface.Put(this, field, 1);
            settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            settle.Tick += delegate { Flush(); };
            slider.ValueChanged += delegate
            {
                if (updating) return;
                editing = false;
                DisplayNumber(slider.Value);
                settle.Stop();
                if (slider.IsMouseCaptureWithin) dragging = true;
                else settle.Start();
            };
            slider.AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler(delegate { Flush(); }), true);
            number.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs args)
            {
                if (number.IsKeyboardFocusWithin) return;
                args.Handled = number.Focus();
            };
            number.GotKeyboardFocus += delegate { number.SelectAll(); };
            number.TextChanged += delegate { if (!updating) { editing = true; SetError(false); } };
            number.PreviewKeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.Key == Key.Enter) { CommitNumber(false); args.Handled = true; }
                if (args.Key == Key.Escape) { ResetNumber(); number.SelectAll(); args.Handled = true; }
                if (args.Key == Key.Up || args.Key == Key.Down) { Step(args.Key == Key.Up ? 1 : -1); args.Handled = true; }
            };
            number.LostKeyboardFocus += delegate { CommitNumber(true); };
            Unloaded += delegate { Flush(); };
        }
        RepeatButton StepButton(string name, int direction)
        {
            var button = new RepeatButton { Focusable = false, IsTabStop = false,
                ToolTip = direction > 0 ? L.T("增加 1%", "Increase by 1%") : L.T("减少 1%", "Decrease by 1%"), Delay = 450, Interval = 110 };
            button.SetResourceReference(StyleProperty, "NumberStep");
            var icon = Surface.Icon("down", 10, Surface.Muted);
            if (direction > 0) { icon.RenderTransformOrigin = new Point(.5,.5); icon.RenderTransform = new RotateTransform(180); }
            button.Content = icon;
            Surface.Accessible(button, name + " " + button.ToolTip);
            button.Click += delegate { Step(direction); };
            return button;
        }
        void Step(int direction)
        {
            double value;
            if (!TryReadNumber(out value)) value = latest;
            number.Text = Math.Min(100, Math.Max(0, value + direction)).ToString("0.##", CultureInfo.CurrentCulture);
            CommitNumber(false);
        }
        void Flush()
        {
            if (!settle.IsEnabled && !dragging) return;
            settle.Stop();
            dragging = false;
            latest = slider.Value;
            write(latest);
        }
        void SetError(bool invalid)
        {
            field.Tag = invalid ? "InvalidPercent" : null;
            number.ToolTip = invalid ? L.T("请输入 0 到 100 之间的数字，例如 21 或 12.59。", "Enter a number from 0 to 100, such as 21 or 12.59.") : inputHint;
            System.Windows.Automation.AutomationProperties.SetHelpText(number, (string)number.ToolTip);
        }
        void DisplayNumber(double value)
        {
            updating = true;
            try
            {
                string text = value.ToString("0.##", CultureInfo.CurrentCulture);
                if (number.Text != text) number.Text = text;
            }
            finally { updating = false; }
            SetError(false);
        }
        bool TryReadNumber(out double value)
        {
            var text = number.Text.Trim().TrimEnd('%', '％').Trim();
            return double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out value)
                && value >= 0 && value <= 100;
        }
        void ResetNumber()
        {
            editing = false;
            Sync(latest);
        }
        void CommitNumber(bool leaving)
        {
            if (!editing) return;
            double value;
            if (!TryReadNumber(out value))
            {
                if (leaving) ResetNumber();
                else { SetError(true); number.SelectAll(); }
                return;
            }
            settle.Stop();
            dragging = false;
            editing = false;
            bool changed = Math.Abs(value - latest) > 0.000001;
            Sync(value);
            if (changed) write(value);
        }
        internal void Sync(double value)
        {
            latest = value;
            if (slider.IsMouseCaptureWithin || settle.IsEnabled || dragging) return;
            updating = true;
            try { slider.Value = value; }
            finally { updating = false; }
            if (!editing) DisplayNumber(value);
        }
    }
}
