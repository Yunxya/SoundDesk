using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace SoundDesk
{
    internal static class Surface
    {
        internal const string Ink = "#242826", Muted = "#575E5A", Divider = "#E3E5E3";
        internal const string Stripe = "#F7F7F7", Header = "#F2F2F2", Hover = "#ECECEC";
        internal const string Selected = "#E5E7E6", Pressed = "#DBDEDC";
        internal const string Graphite = "#565656", Accent = "#376A5A";
        internal const string Canvas = "#F5F5F4", Panel = "#FFFFFF", OnGraphite = "White";

        // Templates and code-created controls share live brushes, including the brushes
        // used in virtualized rows. A binding keeps WPF from freezing them in a Style.
        sealed class Swatch : DependencyObject
        {
            public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
                "Value", typeof(Color), typeof(Swatch));
            public Color Value { get { return (Color)GetValue(ValueProperty); } }
            internal readonly Color Light, Dark;
            internal readonly SolidColorBrush Brush;

            internal Swatch(string light, string dark)
            {
                Light = (Color)ColorConverter.ConvertFromString(light);
                Dark = (Color)ColorConverter.ConvertFromString(dark);
                SetValue(ValueProperty, Light);
                Brush = new SolidColorBrush();
                BindingOperations.SetBinding(Brush, SolidColorBrush.ColorProperty, new Binding {
                    Path = new PropertyPath(ValueProperty), Source = this, Mode = BindingMode.OneWay
                });
            }
        }
        static readonly Dictionary<string, Swatch> swatches = new Dictionary<string, Swatch>();
        static readonly Dictionary<string, SolidColorBrush> named = new Dictionary<string, SolidColorBrush>();
        static readonly Dictionary<SolidColorBrush, AnimationTimeline> animatedFills =
            new Dictionary<SolidColorBrush, AnimationTimeline>();
        internal static bool IsDark { get; private set; }
        static Surface()
        {
            Register("CanvasFill", Canvas, "#181818");
            Register("SurfaceFill", Panel, "#242424");
            Register("StripeFill", Stripe, "#292929");
            Register("HeaderFill", Header, "#2C2C2C");
            Register("Divider", Divider, "#393939");
            Register("Line", "#D6D9D6", "#5E5E5E");
            Register("LineHover", "#888D89", "#8B8B8B");
            Register("ContainerHover", Hover, "#393939");
            Register("ContainerSelected", Selected, "#484B49");
            Register("ContainerPressed", Pressed, "#555855");
            Register("Ink", Ink, "#E9E9E9");
            Register("SecondaryInk", Muted, "#B2B5B3");
            Register("Brand", Accent, "#80D2B6");
            Register("BrandHover", "#2D5B4B", "#6FC29F");
            Register("BrandPressed", "#244C3F", "#A2DBC5");
            Register("OnBrand", "White", "#172920", "OnBrand");
            Register("RailFill", "#626963", "#A7AFAA");
            Register("FocusRing", "#B8CDC2", "#49695A");
            Register("KnobHover", "#F3F3F3", "#393939");
            Register("ScrollThumb", "#73777E", "#999DA0");
            Register("ScrollThumbActive", "#41454C", "#C2C6CA");
            Register("Danger", "#BC3933", "#A03F46");
            Register("DangerHover", "#AD352F", "#B4474D");
            Register("DangerPressed", "#881F1C", "#84383E");
            Register("ErrorBorder", "#D54941", "#DE6670");
            Register("ErrorFill", "#FFF0ED", "#472324");
            Register(null, "#A7242D", "#EC888E");
            Register(null, "#06754E", "#80D2B6");
            Register(null, "#954500", "#ECBF91");
            Register(null, "#854500", "#ECBF91");
            Register(null, "#16B777", "#46BF96");
            Register(null, "#929894", "#858A87");
            Register(null, Graphite, "#4B4B4B");
            Register(null, "#E7E7E7", "#393939");
            EventManager.RegisterClassHandler(typeof(ButtonBase),Mouse.PreviewMouseDownEvent,new MouseButtonEventHandler(ObservePress));
            EventManager.RegisterClassHandler(typeof(ButtonBase),Keyboard.PreviewKeyDownEvent,new KeyEventHandler(ObservePress));
            EventManager.RegisterClassHandler(typeof(ButtonBase), ButtonBase.ClickEvent,new RoutedEventHandler(WaveClicked));
        }

        static readonly DependencyProperty WavePressedProperty = DependencyProperty.RegisterAttached(
            "WavePressed", typeof(bool), typeof(Surface), new PropertyMetadata(false,WavePressedChanged));
        static void ObservePress(object sender, RoutedEventArgs args)
        {
            var button = (ButtonBase)sender;
            var wave = button.Template == null ? null : button.Template.FindName("pressWave",button) as Border;
            if (wave != null && !BindingOperations.IsDataBound(wave,WavePressedProperty))
                wave.SetBinding(WavePressedProperty,new Binding("IsPressed") { Source = button });
        }

        static void WavePressedChanged(DependencyObject sender, DependencyPropertyChangedEventArgs change)
        {
            var wave = (Border)sender;
            if ((bool)change.NewValue)
            {
                StartWave(wave);
                wave.Tag = wave.OpacityMask;
            }
            else
            {
                ReleaseWave(wave);
                // WPF can raise Click just after clearing IsPressed on release.
                var press = wave.Tag;
                if (press != null) wave.Dispatcher.BeginInvoke(new Action(delegate {
                    if (wave.Tag == press) wave.Tag = null;
                }));
            }
        }

        static void WaveClicked(object sender, RoutedEventArgs args)
        {
            var button = (ButtonBase)sender;
            if (button != args.OriginalSource || !button.IsEnabled || !button.IsVisible || button.Template == null) return;
            var wave = button.Template.FindName("pressWave",button) as Border;
            if (wave == null || button.IsPressed || wave.Tag != null) return;
            // Enter, access keys and automation may invoke without a held press.
            StartWave(wave);
            ReleaseWave(wave);
        }

        static void StartWave(Border wave)
        {
            wave.BeginAnimation(UIElement.OpacityProperty,null);
            wave.Opacity = 0;
            wave.OpacityMask = null;
            if (!AllowsMotion(wave) || wave.ActualWidth <= 0 || wave.ActualHeight <= 0) return;
            // The leading edge is skewed by eight degrees and travels the full face.
            double overhang = Math.Ceiling(wave.ActualHeight * .5 * Math.Tan(8 * Math.PI / 180)) + 1;
            var travel = new TranslateTransform(wave.ActualWidth + overhang,0);
            var transform = new TransformGroup();
            transform.Children.Add(new SkewTransform(-8,0,0,wave.ActualHeight / 2));
            transform.Children.Add(travel);
            var mask = new LinearGradientBrush(Colors.White,Colors.Transparent,new Point(-1,0),new Point(1,0)) {
                MappingMode=BrushMappingMode.Absolute, Transform=transform
            };
            wave.OpacityMask = mask;
            wave.Opacity = .22;
            travel.BeginAnimation(TranslateTransform.XProperty,Tween(-overhang,travel.X,200));
        }

        static void ReleaseWave(Border wave)
        {
            var mask = wave.OpacityMask;
            if (mask == null) return;
            var fade = new DoubleAnimation(wave.Opacity,0,TimeSpan.FromMilliseconds(400)) { FillBehavior=FillBehavior.Stop };
            wave.Opacity = 0;
            fade.Completed += delegate {
                if (wave.OpacityMask != mask) return;
                wave.BeginAnimation(UIElement.OpacityProperty,null);
                wave.OpacityMask = null;
                wave.Tag = null;
            };
            wave.BeginAnimation(UIElement.OpacityProperty,fade);
        }

        static void Register(string name, string light, string dark, string key = null)
        {
            var swatch = new Swatch(light, dark);
            swatches.Add(key ?? light, swatch);
            if (name != null) named.Add(name, swatch.Brush);
        }

        static Application themedApplication;
        internal static void ApplyTheme(Application app, bool dark)
        {
            if (themedApplication != app)
            {
                foreach (var entry in named) app.Resources[entry.Key] = entry.Value;
                if (themedApplication == null)
                    EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                        new RoutedEventHandler(WindowLoaded));
                themedApplication = app;
            }
            if (IsDark != dark)
            {
                // An animation's RGB keyframes still belong to the previous palette.
                // Reveal the live base brush immediately, including on a fast second click.
                var activeBrushes = new List<SolidColorBrush>(animatedFills.Keys);
                animatedFills.Clear();
                foreach (var brush in activeBrushes) brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
            }
            IsDark = dark;
            foreach (var swatch in swatches.Values)
                swatch.SetValue(Swatch.ValueProperty, dark ? swatch.Dark : swatch.Light);
            foreach (Window window in app.Windows) SetCaptionTheme(window);
        }

        static void WindowLoaded(object sender, RoutedEventArgs args)
        {
            if (sender == args.OriginalSource) SetCaptionTheme((Window)sender);
        }
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        static void SetCaptionTheme(Window window)
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;
            int value = IsDark && !SystemParameters.HighContrast ? 1 : 0;
            // On older Windows releases the compositor simply rejects the attribute.
            DwmSetWindowAttribute(handle, 20, ref value, sizeof(int));
        }
        static readonly Dictionary<string, string> paths = new Dictionary<string, string> {
            {"mix", "M4,3 V11 M4,16 V21 M12,3 V6 M12,11 V21 M20,3 V14 M20,19 V21 M1.5,11.5 H6.5 V15 H1.5 Z M9.5,6.5 H14.5 V10 H9.5 Z M17.5,14.5 H22.5 V18 H17.5 Z"},
            {"archive", "M3,4 H21 V8 H3 Z M5,8 V20 H19 V8 M10,12 H14"},
            {"settings", "M9.4,2.5 H14.6 L15.2,5.1 L17,6.1 L19.5,5.4 L22,9.8 L20.1,11.6 V13 L22,14.7 L19.5,19 L17,18.3 L15.2,19.3 L14.6,21.8 H9.4 L8.8,19.3 L7,18.3 L4.5,19 L2,14.7 L3.9,13 V11.6 L2,9.8 L4.5,5.4 L7,6.1 L8.8,5.1 Z M15.3,12.2 A3.3,3.3 0 1 1 8.7,12.2 A3.3,3.3 0 1 1 15.3,12.2"},
            {"check", "M4,12 L9,17 L20,6"},
            {"help", "M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 M9,9 A3,3 0 1 1 13.5,11.6 Q12,12.3 12,14 M12,17 H12.05"},
            {"refresh", "M20,9 A8,8 0 0 0 5.2,6.8 L3.5,9 M3.5,4 V9 H8.5 M4,15 A8,8 0 0 0 18.8,17.2 L20.5,15 M20.5,20 V15 H15.5"},
            {"device", "M6,2.5 H18 Q19.5,2.5 19.5,4 V20 Q19.5,21.5 18,21.5 H6 Q4.5,21.5 4.5,20 V4 Q4.5,2.5 6,2.5 Z M13.4,7.3 A1.4,1.4 0 1 1 10.6,7.3 A1.4,1.4 0 1 1 13.4,7.3 M15.6,15 A3.6,3.6 0 1 1 8.4,15 A3.6,3.6 0 1 1 15.6,15"},
            {"speaker", "M3,9 H7 L12,5 V19 L7,15 H3 Z M15.5,8.5 Q19,12 15.5,15.5 M18,5.5 Q24,12 18,18.5"},
            {"mute", "M3,9 H7 L12,5 V19 L7,15 H3 Z M16,9 L22,15 M22,9 L16,15"},
            {"chevron", "M8.5,4.5 L16,12 8.5,19.5"},
            {"down", "M4.5,8.5 L12,16 19.5,8.5"},
            {"search", "M16.5,10.5 A6.5,6.5 0 1 1 3.5,10.5 A6.5,6.5 0 1 1 16.5,10.5 M15.4,15.4 L21,21"},
            {"window", "M3,4 H21 V20 H3 Z M3,9 H21 M6,6.5 H6.2 M8.8,6.5 H9"},
            {"sound", "M3,10 V14 M7.5,6 V18 M12,3 V21 M16.5,8 V16 M21,10 V14"},
            {"clock", "M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 M12,6 V12 L16,14"}
        };

        public static SolidColorBrush Brush(string hex)
        {
            Swatch swatch;
            if (swatches.TryGetValue(hex, out swatch)) return swatch.Brush;
            return (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
        }

        internal static SolidColorBrush ThemeSample(string role, bool dark)
        {
            var swatch = swatches[role];
            var brush = new SolidColorBrush(dark ? swatch.Dark : swatch.Light);
            brush.Freeze();
            return brush;
        }

        public static TextBlock Text(string text, double size, string color, FontWeight weight)
        {
            return new TextBlock { Text = text, FontSize = size, FontWeight = weight, Foreground = Brush(color),
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        }
        public static TextBlock Label(string text, double size = 14)
        {
            return Text(text, size, Muted, FontWeights.Normal);
        }
        public static Border Card(UIElement child)
        {
            return new Border { Background = Brush(Panel), BorderBrush = Brush(Divider), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Child = child, SnapsToDevicePixels = true };
        }
        public static Button Button(string text, Action click)
        {
            var button = new Button { Content = text };
            button.Click += delegate { click(); };
            return button;
        }
        public static Grid Columns(params GridLength[] widths)
        {
            var grid = new Grid();
            foreach (var width in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            return grid;
        }
        public static GridLength Star(double width = 1) { return new GridLength(width, GridUnitType.Star); }
        public static GridLength Px(double width) { return new GridLength(width); }
        public static void Put(Grid grid, UIElement item, int column)
        {
            Grid.SetColumn(item, column);
            grid.Children.Add(item);
        }
        public static FrameworkElement Icon(string name, double size, string color = null)
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            var path = new Path { Data = Geometry.Parse(paths[name]), StrokeThickness = 1.7,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
            if (color != null) path.Stroke=Brush(color);
            else path.SetBinding(Path.StrokeProperty,new Binding("Foreground") {
                RelativeSource=new RelativeSource(RelativeSourceMode.FindAncestor,typeof(Button),1) });
            canvas.Children.Add(path);
            return new Viewbox { Width = size, Height = size, Child = canvas, IsHitTestVisible = false };
        }
        public static Border Tile(string icon, double side, double iconSize, string background, string foreground)
        {
            return new Border { Width = side, Height = side, Background = Brush(background), CornerRadius = new CornerRadius(side / 5),
                Child = Icon(icon, iconSize, foreground), VerticalAlignment = VerticalAlignment.Center };
        }
        public static StackPanel IconLabel(string icon, string label, string color)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(Icon(icon, 16, color));
            var caption = Text(label, 14, color, FontWeights.Normal);
            caption.Margin = new Thickness(7, 0, 0, 0);
            line.Children.Add(caption);
            return line;
        }
        public static void Accessible(DependencyObject element, string name)
        {
            AutomationProperties.SetName(element, name);
        }
        public static string Percent(double value) { return value.ToString("0.##") + "%"; }

        public static Grid SearchBox(TextBox input, string placeholder, bool icon = false)
        {
            var field = new Grid { Width = input.Width };
            input.Width = double.NaN;
            int inset = icon ? 32 : 10;
            input.Padding = new Thickness(inset,4,8,4);
            input.HorizontalContentAlignment = HorizontalAlignment.Left;
            field.Children.Add(input);
            if (icon)
            {
                var lens = Icon("search",16,Muted);
                lens.HorizontalAlignment = HorizontalAlignment.Left;
                lens.Margin = new Thickness(10,0,0,0);
                field.Children.Add(lens);
            }
            var hint = Label(placeholder,14);
            hint.Margin = new Thickness(inset + 2 + input.BorderThickness.Left,0,8,0);
            hint.IsHitTestVisible = false;
            field.Children.Add(hint);
            Action update = delegate
            {
                hint.Visibility = input.Text.Length == 0 && !input.IsKeyboardFocusWithin ? Visibility.Visible : Visibility.Hidden;
            };
            input.TextChanged += delegate { update(); };
            input.IsKeyboardFocusWithinChanged += delegate { update(); };
            update();
            return field;
        }

        internal static bool MotionEnabled { get { return SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast; } }

        internal static bool AllowsMotion(FrameworkElement element)
        {
            return MotionEnabled && !Equals(element.TryFindResource(SystemParameters.ClientAreaAnimationKey), false)
                && !Equals(element.TryFindResource(SystemParameters.HighContrastKey), true);
        }
        internal static ComboBox SelectBox(double minimumWidth = 0)
        {
            var box = new SelectControl { MinWidth = minimumWidth };
            box.SetResourceReference(FrameworkElement.StyleProperty,typeof(ComboBox));
            return box;
        }
        internal static void Rotate(RotateTransform turn, double target, bool animate)
        {
            double from = turn.Angle;
            turn.BeginAnimation(RotateTransform.AngleProperty, null);
            turn.Angle = target;
            if (animate && from != target)
                turn.BeginAnimation(RotateTransform.AngleProperty, Tween(from,target,200));
        }
        internal static void Transition(SolidColorBrush brush, SolidColorBrush target, int milliseconds = 200, bool animate = true)
        {
            var current = brush.Color;
            animatedFills.Remove(brush);
            brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
            BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty, new Binding {
                Path = new PropertyPath(SolidColorBrush.ColorProperty), Source = target, Mode = BindingMode.OneWay
            });
            if (animate && MotionEnabled && current != target.Color)
            {
                var duration = TimeSpan.FromMilliseconds(milliseconds);
                var animation = new ColorAnimationUsingKeyFrames { Duration = duration, FillBehavior = FillBehavior.Stop };
                animation.KeyFrames.Add(new DiscreteColorKeyFrame(current,KeyTime.FromTimeSpan(TimeSpan.Zero)));
                animation.KeyFrames.Add(new SplineColorKeyFrame(target.Color,KeyTime.FromTimeSpan(duration),new KeySpline(.38,0,.24,1)));
                animatedFills[brush] = animation;
                animation.Completed += delegate {
                    AnimationTimeline active;
                    if (animatedFills.TryGetValue(brush, out active) && active == animation)
                    {
                        animatedFills.Remove(brush);
                        brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                    }
                };
                brush.BeginAnimation(SolidColorBrush.ColorProperty, animation);
            }
        }
        internal static DoubleAnimationUsingKeyFrames Tween(double from, double to, int milliseconds)
        {
            var duration = TimeSpan.FromMilliseconds(milliseconds);
            var animation = new DoubleAnimationUsingKeyFrames { Duration = duration, FillBehavior = FillBehavior.Stop };
            animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            animation.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(duration), new KeySpline(.38, 0, .24, 1)));
            return animation;
        }
    }

    internal sealed class SelectControl : ComboBox
    {
        RotateTransform turn;
        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            var arrow = GetTemplateChild("selectArrow") as FrameworkElement;
            if (arrow != null) arrow.RenderTransform = turn = new RotateTransform(IsDropDownOpen ? 180 : 0);
        }
        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            // Native Popup.Closed can arrive after its fade. Rotate immediately
            // when the ComboBox changes state, even when the user reopens it.
            if (turn != null && e.Property == IsDropDownOpenProperty)
                Surface.Rotate(turn,IsDropDownOpen ? 180 : 0,IsLoaded && Surface.AllowsMotion(this));
        }
    }

    internal sealed class NavigationButton : Button
    {
        readonly SolidColorBrush fill = new SolidColorBrush();
        readonly Grid line;
        readonly TextBlock label;
        bool selected;
        internal NavigationButton()
        {
            SetResourceReference(StyleProperty,"NavigationButton");
            Background = fill;
            UpdateFill();
        }
        internal NavigationButton(string symbol,string title) : this()
        {
            line=Surface.Columns(Surface.Px(20),Surface.Star());
            label=new TextBlock { Text=title, VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(10,0,0,0) };
            Surface.Put(line,Surface.Icon(symbol,18),0);
            Surface.Put(line,label,1);
            Content=line;
            Foreground=Surface.Brush(Surface.Muted);
        }
        internal void SetCompact(bool compact)
        {
            Padding=new Thickness(compact ? 7 : 12,5,compact ? 7 : 12,5);
            line.HorizontalAlignment=compact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            label.Visibility=compact ? Visibility.Collapsed : Visibility.Visible;
        }
        internal void SetCaption(string title)
        {
            label.Text = title;
            ToolTip = title;
            Surface.Accessible(this, title);
            System.Windows.Automation.AutomationProperties.SetItemStatus(this, selected ? L.T("当前页面", "Current page") : "");
        }
        internal void SetSelected(bool value)
        {
            if (selected == value) return;
            selected = value;
            Foreground=Surface.Brush(value ? Surface.Ink : Surface.Muted);
            FontWeight=value ? FontWeights.SemiBold : FontWeights.Normal;
            System.Windows.Automation.AutomationProperties.SetItemStatus(this, value ? L.T("当前页面", "Current page") : "");
            UpdateFill();
        }
        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (e.Property == IsMouseOverProperty || e.Property == IsPressedProperty) UpdateFill();
        }
        void UpdateFill()
        {
            if (fill == null) return;
            var target = IsPressed ? Surface.Brush(Surface.Pressed) :
                IsMouseOver && !selected ? Surface.Brush(Surface.Hover) : Brushes.Transparent;
            Surface.Transition(fill,target,180,IsLoaded && Surface.AllowsMotion(this));
        }
    }

    // A disclosure can reverse before the current animation completes. Both controls
    // start the next transition at the height currently on screen.
    internal sealed class DisclosureMotion
    {
        readonly Border host;
        readonly RotateTransform arrow;
        int revision;
        internal bool Expanded { get; private set; }
        internal DisclosureMotion(Border host, RotateTransform arrow)
        {
            this.host = host; this.arrow = arrow;
            host.ClipToBounds = true;
            host.Visibility = Visibility.Collapsed;
        }
        internal void SetExpanded(bool expand, bool animate)
        {
            Expanded = expand;
            int ticket = ++revision;
            double from = host.IsVisible ? host.ActualHeight : 0;
            animate = animate && host.IsLoaded && Surface.AllowsMotion(host);
            Surface.Rotate(arrow,expand ? 90 : 0,animate);
            host.BeginAnimation(FrameworkElement.HeightProperty,null);
            host.Height = double.NaN;
            host.Visibility = expand || animate ? Visibility.Visible : Visibility.Collapsed;
            host.IsHitTestVisible = expand;
            if (!animate) return;
            double width = ((FrameworkElement)host.Parent).ActualWidth;
            host.Child.Measure(new Size(Math.Max(1,width),Double.PositiveInfinity));
            var resize = Surface.Tween(from,expand ? host.Child.DesiredSize.Height : 0,240);
            resize.FillBehavior = FillBehavior.HoldEnd;
            resize.Completed += delegate
            {
                if (ticket != revision) return;
                host.BeginAnimation(FrameworkElement.HeightProperty,null);
                if (!Expanded) host.Visibility = Visibility.Collapsed;
            };
            host.BeginAnimation(FrameworkElement.HeightProperty,resize);
        }
    }
}
