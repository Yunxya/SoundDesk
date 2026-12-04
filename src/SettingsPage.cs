using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace SoundDesk
{
    internal sealed class SettingsPage : Border
    {
        readonly RadioButton lightChoice, darkChoice;
        readonly Button replay;
        bool updating;

        internal SettingsPage(bool dark, Action<bool> changeTheme, Action replayGuide)
        {
            var page = new StackPanel();
            page.Children.Add(Surface.Text("设置", 24, Surface.Ink, FontWeights.SemiBold));
            var body = new StackPanel();
            var card = Surface.Card(body);
            card.Margin = new Thickness(0, 16, 0, 0);
            page.Children.Add(card);

            var themes = new StackPanel { Margin = new Thickness(20, 18, 20, 20) };
            themes.Children.Add(Surface.Text("外观主题", 16, Surface.Ink, FontWeights.SemiBold));
            var choices = Surface.Columns(Surface.Star(), Surface.Px(12), Surface.Star());
            choices.MaxWidth = 420;
            choices.HorizontalAlignment = HorizontalAlignment.Left;
            choices.Margin = new Thickness(0, 14, 0, 0);
            lightChoice = ThemeChoice("浅色", false);
            darkChoice = ThemeChoice("深色", true);
            Surface.Put(choices, lightChoice, 0);
            Surface.Put(choices, darkChoice, 2);
            themes.Children.Add(choices);
            body.Children.Add(themes);
            body.Children.Add(new Border { Height = 1, Background = Surface.Brush(Surface.Divider) });

            var tutorial = Surface.Columns(Surface.Star(), GridLength.Auto);
            tutorial.Margin = new Thickness(20, 16, 20, 16);
            Surface.Put(tutorial, Surface.Text("新手引导", 16, Surface.Ink, FontWeights.SemiBold), 0);
            replay = Surface.Button("重看新手引导", replayGuide);
            Surface.Accessible(replay, "重看新手引导");
            AutomationProperties.SetAutomationId(replay, "ReplayGuide");
            Surface.Put(tutorial, replay, 1);
            body.Children.Add(tutorial);
            Child = new BackTop(new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });

            Action<bool> choose = delegate(bool isDark)
            {
                lightChoice.IsTabStop = !isDark;
                darkChoice.IsTabStop = isDark;
                if (!updating) changeTheme(isDark);
            };
            lightChoice.Checked += delegate { choose(false); };
            darkChoice.Checked += delegate { choose(true); };
            choices.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key != Key.Left && e.Key != Key.Right) return;
                var other = darkChoice.IsChecked == true ? lightChoice : darkChoice;
                other.IsChecked = true;
                other.Focus();
                e.Handled = true;
            };
            SelectTheme(dark);
        }

        internal void FocusReplay() { replay.Focus(); }

        internal void SelectTheme(bool dark)
        {
            updating = true;
            try { (dark ? darkChoice : lightChoice).IsChecked = true; }
            finally { updating = false; }
        }

        static RadioButton ThemeChoice(string title, bool dark)
        {
            var option = new RadioButton { Content = Preview(dark), MinWidth = 148, Tag = title };
            option.SetResourceReference(StyleProperty, "ThemeChoice");
            Surface.Accessible(option, title);
            AutomationProperties.SetAutomationId(option, dark ? "ThemeDark" : "ThemeLight");
            return option;
        }

        // The samples retain their own palette so the two appearances can be compared side by side.
        static Border Preview(bool dark)
        {
            var canvas = Surface.ThemeSample(Surface.Canvas, dark);
            var surface = Surface.ThemeSample(Surface.Panel, dark);
            var rule = Surface.ThemeSample(Surface.Divider, dark);
            var rail = Surface.ThemeSample(Surface.Muted, dark);
            var accent = Surface.ThemeSample(Surface.Accent, dark);
            var layout = Surface.Columns(Surface.Px(25), Surface.Star());
            layout.Background = canvas;
            var sidebar = new StackPanel { Background = surface };
            for (int i = 0; i < 3; i++)
            {
                sidebar.Children.Add(new Border { Height = 3, Width = i == 0 ? 13 : 9, CornerRadius = new CornerRadius(1.5),
                    HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(5, i == 0 ? 8 : 4, 0, 0),
                    Background = i == 0 ? accent : rule });
            }
            Surface.Put(layout, sidebar, 0);
            var mixer = new StackPanel { Margin = new Thickness(9, 6, 8, 6) };
            mixer.Children.Add(new Border { Width = 24, Height = 3, CornerRadius = new CornerRadius(1.5), Background = rail,
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 4) });
            var sliders = new StackPanel { Margin = new Thickness(6, 2, 6, 2) };
            for (int i = 0; i < 2; i++)
            {
                var track = Surface.Columns(Surface.Star(i == 0 ? 2 : 1), Surface.Star(i == 0 ? 1 : 2));
                track.Background = rule;
                track.Height = 2;
                track.Margin = new Thickness(0, 3, 0, 3);
                Surface.Put(track, new Border { Background = rail }, 0);
                Surface.Put(track, new Border { Width = 4, Height = 4, Margin = new Thickness(-2, -1, 0, -1),
                    Background = accent, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left }, 1);
                sliders.Children.Add(track);
            }
            mixer.Children.Add(new Border { Background = surface, CornerRadius = new CornerRadius(2), Child = sliders });
            Surface.Put(layout, mixer, 1);
            return new Border { BorderBrush = rule, BorderThickness = new Thickness(1), Child = layout, IsHitTestVisible = false };
        }

    }
}
