using System;
using System.Collections.Generic;
using System.Reflection;
using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

namespace SoundDesk
{
    internal static class Program
    {
        internal static void LoadTheme(Application application)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("SoundDesk.Theme.xaml"))
                application.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(stream));
        }
        [STAThread]
        public static void Main()
        {
            try
            {
                string sid = WindowsIdentity.GetCurrent().User.Value;
                string name = @"Local\SoundDesk." + sid;
                using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Show"))
                using (var owner = new Mutex(false, name + ".Monitor"))
                {
                    bool acquired;
                    try { acquired = owner.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired) { signal.Set(); return; }
                    try
                    {
                        Run(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SoundDesk"), signal);
                    }
                    finally { owner.ReleaseMutex(); }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("SoundDesk 未能启动。\n" + ex.GetBaseException().Message, "SoundDesk", MessageBoxButton.OK, MessageBoxImage.Error);
                Environment.ExitCode = 1;
            }
        }
        internal static void Run(string historyFolder, EventWaitHandle signal)
        {
            var app = new Application();
            LoadTheme(app);
            var window = new Shell(historyFolder);
            RegisteredWaitHandle registration = null;
            if (signal != null)
                registration = ThreadPool.RegisterWaitForSingleObject(signal, delegate {
                    window.Dispatcher.BeginInvoke(new Action(delegate {
                        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                        window.Activate();
                    }));
                }, null, Timeout.Infinite, false);
            try { app.Run(window); }
            finally { if (registration != null) registration.Unregister(null); }
        }
    }

    internal sealed class Shell : Window
    {
        readonly Grid root = new Grid();
        readonly Grid layout;
        readonly NavigationRail rail;
        readonly StackPanel navigation, footer;
        readonly PageFrame content;
        readonly SyncStatus sync;
        readonly StackPanel brandText;
        readonly Border brand;
        readonly LivePage live;
        SavedPage saved;
        InventoryPage inventory;
        HistoryPage history;
        SettingsPage settings;
        FrameworkElement helpPage;
        GuideOverlay guide;
        readonly UserPreferences preferences;
        int guideOrigin;
        readonly ChangeJournal journal;
        readonly AudioMonitor monitor;
        readonly DispatcherTimer coalesce;
        int eventUiPending;
        string monitorStatus = "正在连接音频服务";
        readonly List<NavigationButton> navButtons = new List<NavigationButton>();
        readonly string[] titles = { "音量调节", "默认音量", "设备总览", "变动记录", "使用说明", "设置" };
        readonly string[] symbols = { "mix", "archive", "device", "clock", "help", "settings" };
        int selected;
        bool compact;

        internal Shell(string historyFolder)
        {
            preferences = new UserPreferences(historyFolder);
            Surface.ApplyTheme(Application.Current, preferences.Dark);
            Title = "SoundDesk";
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
            FontSize = 14;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            var area = SystemParameters.WorkArea;
            Width = Math.Min(1120, area.Width); Height = Math.Min(736, area.Height);
            MinWidth = Math.Min(640, area.Width); MinHeight = Math.Min(460, area.Height);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = (Brush)FindResource("CanvasFill");
            layout = Surface.Columns(Surface.Px(232), Surface.Star());
            var side = new DockPanel { LastChildFill = true };
            rail = new NavigationRail(side);
            var sideBorder = new Border { Background = Surface.Brush(Surface.Panel), BorderThickness = new Thickness(0,0,1,0),
                BorderBrush = Surface.Brush(Surface.Divider), Child = rail };
            var logo = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            logo.Children.Add(Surface.Tile("sound", 38, 26, Surface.Graphite, Surface.OnGraphite));
            brandText = new StackPanel { Margin = new Thickness(10,0,0,0), VerticalAlignment = VerticalAlignment.Center };
            var wordmark = Surface.Text("SoundDesk", 21, Surface.Ink, FontWeights.SemiBold);
            wordmark.FontFamily = new FontFamily("Segoe UI");
            brandText.Children.Add(wordmark);
            logo.Children.Add(brandText);
            brand = new Border { Padding = new Thickness(18,17,8,16), Child = logo };
            DockPanel.SetDock(brand, Dock.Top); side.Children.Add(brand);
            footer = new StackPanel { Margin = new Thickness(10,0,10,14) };
            DockPanel.SetDock(footer, Dock.Bottom); side.Children.Add(footer);
            navigation = new StackPanel { Margin = new Thickness(10,12,10,0) }; side.Children.Add(navigation);
            for (int i = 0; i < titles.Length; i++)
            {
                int index = i;
                var button = new NavigationButton(symbols[i],titles[i]);
                button.Click += delegate { Navigate(index); };
                button.MinHeight = 42; button.Margin = new Thickness(0,0,0,4);
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.ToolTip = titles[i]; Surface.Accessible(button, titles[i]);
                navButtons.Add(button);
                if (i >= 4) footer.Children.Add(button); else navigation.Children.Add(button);
            }
            sync = new SyncStatus(titles);
            footer.Children.Add(sync);
            Surface.Put(layout, sideBorder, 0);
            content = new PageFrame();
            Surface.Put(layout, content, 1);
            root.Children.Add(layout); Content = root;
            live = new LivePage((time,problem) => sync.Report(0,time,problem), name => { Navigate(1); saved.FindApplication(name); });
            journal = new ChangeJournal(historyFolder);
            // UI painting is independent of the journal's grouping interval.
            coalesce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            coalesce.Tick += delegate
            {
                coalesce.Stop();
                Interlocked.Exchange(ref eventUiPending, 0);
                if (selected == 0) live.NotifyChange();
                if (selected == 2 && inventory != null) inventory.NotifyChange();
                if (selected == 3 && history != null) history.Sync();
            };
            monitor = new AudioMonitor(change => {
                journal.Add(change);
                RefreshAfterNotification();
            }, status => {
                if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(delegate {
                    monitorStatus = status;
                    if (history != null) history.SetStatus(status);
                }));
            }, RefreshAfterNotification);
            Loaded += delegate { monitor.Start(); };
            ContentRendered += OnFirstRender;
            Closed += delegate { coalesce.Stop(); monitor.Dispose(); journal.Dispose(); };
            Navigate(0);
            SizeChanged += delegate { bool small = ActualWidth < 992; if (small != compact) { compact = small; UpdateRail(); } };
            PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key != Key.F5) return;
                e.Handled = true;
                if (guide != null) return;
                if (selected == 0) live.RefreshNow(); else if (selected == 1) saved.RefreshNow();
                else if (selected == 2) inventory.RefreshNow(); else if (selected == 3) history.Sync();
            };
        }
        void OnFirstRender(object sender, EventArgs e)
        {
            ContentRendered -= OnFirstRender;
            if (!preferences.GuideSeen) StartGuide();
        }
        void StartGuide()
        {
            if (guide != null) return;
            guideOrigin = selected;
            guide = new GuideOverlay(ShowGuideStep, EndGuide);
            root.Children.Add(guide);
            layout.IsHitTestVisible = false;
            guide.Start();
        }
        FrameworkElement ShowGuideStep(int step)
        {
            int page = step < 2 ? 0 : step == 4 ? 5 : step;
            if (selected != page) Navigate(page);
            if (step == 0) return live.DeviceGuideTarget;
            if (step == 1) return live.SessionGuideTarget;
            return navButtons[page];
        }
        void EndGuide()
        {
            root.Children.Remove(guide);
            guide = null;
            layout.IsHitTestVisible = true;
            if (selected != guideOrigin) Navigate(guideOrigin);
            if (guideOrigin == 5) settings.FocusReplay();
            else navButtons[guideOrigin].Focus();
            if (!preferences.GuideSeen) SavePreference(preferences.MarkGuideSeen);
        }
        void ChangeTheme(bool dark)
        {
            Surface.ApplyTheme(Application.Current, dark);
            SavePreference(() => preferences.SetDark(dark));
        }
        void SavePreference(Action save)
        {
            try { save(); }
            catch (IOException) { ShowPreferenceError(); }
            catch (UnauthorizedAccessException) { ShowPreferenceError(); }
        }
        void ShowPreferenceError()
        {
            MessageBox.Show(this, "本次选择已生效。要在下次打开时也保留这个选择，请检查磁盘空间，以及是否可以向 SoundDesk 的数据文件夹写入文件。",
                "设置未保存", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        void RefreshAfterNotification()
        {
            if (Interlocked.Exchange(ref eventUiPending,1) == 0 && !Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => coalesce.Start()));
        }
        void Navigate(int index)
        {
            if (index==selected && content.Current!=null) return;
            selected = index;
            if (index == 0) content.Show(live);
            if (index == 1)
            {
                if (saved == null)
                {
                    saved = new SavedPage(() => Navigate(3));
                    saved.SyncStatusChanged += (time,problem) => sync.Report(1,time,problem);
                }
                // SavedPage starts a fresh read when its visible watcher attaches.
                content.Show(saved);
            }
            if (index == 2)
            {
                if (inventory == null)
                {
                    inventory = new InventoryPage((id, session) => { live.SelectDevice(id, session); Navigate(0); });
                    inventory.SyncStatusChanged += (time,problem) => sync.Report(2,time,problem);
                }
                content.Show(inventory); inventory.Reload();
            }
            if (index == 3)
            {
                if (history == null)
                {
                    history = new HistoryPage(journal);
                    history.SyncStatusChanged += (time,problem) => sync.Report(3,time,problem);
                }
                content.Show(history); history.SetStatus(monitorStatus); history.Sync();
            }
            if (index == 4) content.Show(helpPage ?? (helpPage=Help()));
            if (index == 5)
            {
                if (settings == null) settings = new SettingsPage(Surface.IsDark, ChangeTheme, StartGuide);
                content.Show(settings);
            }
            UpdateRail();
        }
        void UpdateRail()
        {
            layout.ColumnDefinitions[0].Width = Surface.Px(compact ? 64 : 232);
            brand.Padding = compact ? new Thickness(12,17,0,16) : new Thickness(18,17,8,16);
            brandText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            sync.ShowPage(selected,compact);
            double padding=compact ? 16 : 24;
            content.Margin = new Thickness(padding);
            rail.Select(navButtons[selected]);
            for (int i = 0; i < navButtons.Count; i++)
            {
                var b = navButtons[i];
                b.SetSelected(selected == i);
                b.SetCompact(compact);
            }
        }
        FrameworkElement Help()
        {
            var panel = new StackPanel();
            panel.Children.Add(Surface.Text("使用说明", 24, Surface.Ink, FontWeights.SemiBold));
            var sections = new[] {
                new[]{ "怎么看每台设备上有哪些软件在用？", "打开「设备总览」，点设备名称，就能展开或收起使用它的软件。也可以直接搜设备、软件或窗口名称，匹配的设备会自动展开，清空搜索后会恢复原状。「全部展开」和「全部收起」只影响当前筛选结果。找到想调的那一行，点右侧的「去调节」。" },
                new[]{ "声音变小了，先查哪里？", "打开「音量调节」，先选对扬声器、耳机或麦克风。如果所有软件都偏小，先看设备主音量，再展开「分声道调节」检查各声道。设备支持左右声道单独调节时，可以看看是不是只有一边偏小。如果只有一个软件声音小，就在下方找到它，拖滑块调音量，点小喇叭切换静音。" },
                new[]{ "软件每次重开声音都很小，怎么办？", "打开「默认音量」，按软件或设备名称查找 Windows 为下次启动记住的音量。找到可修改的记录后，先彻底退出对应软件。如果它还在任务栏右下角的托盘里，也要从那里退出。再打开记录详情，修改并保存。SoundDesk 会自动备份原来的设置，改错了可以点「恢复备份」。要查软件运行期间的临时变化，请打开「变动记录」。" },
                new[]{ "为什么几个窗口的音量会一起变？", "几个窗口或浏览器标签页共用同一条音量控制时，调其中一个，其他几个也会跟着变。同一个软件也可能在列表里有几条独立的音量控制，可以分别调节。展开软件名称可以查看相关窗口。看到「多个程序共用」时，可以把鼠标移到应用名称上。提示里的 PID 是创建这组音量控制的程序编号，可以在任务管理器中查找。" },
                new[]{ "开麦、通话或听写时，音乐变小怎么查？", "先打开 SoundDesk，再试一次会让音乐变小的操作。之后打开「变动记录」，搜索播放器或扬声器名称，看设备、软件或左右声道在什么时间变小，又在什么时候恢复。选中一条记录，可以看 Windows 提供的来源信息。「通信活动」表示 Windows 检测到通话开始或结束。有时系统只报告这个时间，没有报告音量降了多少。" },
                new[]{ "怎么输入精确音量？为什么有时会差一点？", "在滑块右侧输入想要的百分比，例如输入 21，按 Enter 确认，按 Esc 取消。有些音箱或声卡的音量分成固定档位。输入的数字落在两档之间时，设备会选最接近的一档，界面显示实际生效的数值。" },
                new[]{ "普通记录和详细记录有什么区别？", "主音量带着左右声道一起变化时，「普通记录」用一行显示主音量。如果主音量没变，Windows 在同一次通知中报告左右两边一起调低或调高，就显示「左右声道」。只调一边，就显示「左声道」或「右声道」。连续调节会合成一条，停顿 1 秒后再调会另起一条。想看各个声道每次的数值，先点「开启详细记录」，重现后可以停止记录或导出 CSV。「清空全部」会同时删除两类记录。" },
                new[]{ "怎么刷新？有哪些常用快捷键？", "在「音量调节」「设备总览」和「默认音量」中，点右上角「刷新」或按 F5 可以重新读取数据。四个数据页左下角都会显示当前页面上次读取成功的时间。看到「部分同步」时，把鼠标放在上面可以看原因。向下翻看长列表或使用说明时，点内容区右下方、竖滚动条左侧的小箭头，可以回到开头。按 Tab 可以在按钮、输入框等控件之间移动。选中滑块后，按方向键微调音量。在「设备总览」选中设备标题后，按 ← 收起，按 → 展开。" },
                new[]{ "怎么换主题或重看新手引导？", "点左下角「设置」，选择「浅色」或「深色」。选中后立即生效，下次打开也会沿用。首次打开 SoundDesk 时会出现五步引导，中途可以跳过。以后想再看一遍，回到「设置」点「重看新手引导」即可。" }
            };
            foreach (var entry in sections)
            {
                var section = new StackPanel { Margin = new Thickness(20,16,20,18) };
                section.Children.Add(Surface.Text(entry[0],16,Surface.Ink,FontWeights.SemiBold));
                var description = Surface.Label(entry[1],14); description.TextWrapping = TextWrapping.Wrap;
                description.Margin = new Thickness(0,8,0,0); description.LineHeight = 23; section.Children.Add(description);
                var card = new HelpSection(entry[0], section) { Margin = new Thickness(0,14,0,0) };
                panel.Children.Add(card);
            }
            return new BackTop(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        }
    }
}
