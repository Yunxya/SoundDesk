using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SoundDesk
{
    internal sealed class SavedPage : DockPanel
    {
        internal event Action<DateTime?,string> SyncStatusChanged;
        private const string Ink = Surface.Ink;
        private const string Secondary = Surface.Muted;
        private readonly TextBox search = new TextBox();
        private readonly RefreshFeedback refreshFeedback;
        private readonly ComboBox devices = Surface.SelectBox();
        private readonly TextBlock count = Surface.Text("", 14, Secondary, FontWeights.Normal);
        private readonly TextBlock feedback = Surface.Text("", 14, Secondary, FontWeights.Normal);
        private readonly TextBlock empty = Surface.Text("", 14, Secondary, FontWeights.Normal);
        private readonly DataGrid table = new DataGrid();
        private readonly List<Entry> entries = new List<Entry>();
        private readonly ObservableCollection<Entry> visible = new ObservableCollection<Entry>();
        private readonly Func<List<SavedRecord>> read;
        private readonly string watchPath;
        private readonly DispatcherTimer mergeChanges = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        private SavedStoreWatcher watcher;
        private bool loading, pending, editing, bindingChoices, watching;
        private string readError;
        private int generation, dispatchPending;

        private sealed class DeviceChoice
        {
            public string Id { get; set; }
            public string Label { get; set; }
            public override string ToString() { return Label; }
        }

        private sealed class Entry : INotifyPropertyChanged
        {
            public SavedRecord Record { get; set; }
            public string App { get { return Display(Record.Name, L.T("未命名应用", "Unnamed app")); } }
            public bool HasSiblings { get; set; }
            public string RecordLabel { get { return HasSiblings ? L.T("记录 ", "Entry ") + Record.Key : ""; } }
            public string Device { get { return Display(Record.DeviceName, Display(Record.DeviceId, L.T("未知设备", "Unknown device"))); } }
            public string DeviceKey { get { return Display(Record.DeviceId, Record.DeviceName) ?? ""; } }
            public string Master { get { return Percent(Record.Volume); } }
            public string Channels { get { return Percent(Record.Left) + " / " + Percent(Record.Right); } }
            public event PropertyChangedEventHandler PropertyChanged;
            public void Update(SavedRecord next, bool siblings)
            {
                var old = Record;
                bool redraw = old == null || old.Name != next.Name || old.DeviceName != next.DeviceName ||
                    old.Volume != next.Volume || old.Left != next.Left || old.Right != next.Right || siblings != HasSiblings;
                Record = next; HasSiblings = siblings;
                if (redraw && PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(null));
            }
        }

        public SavedPage() : this(null) { }
        public SavedPage(Action openHistory) : this(openHistory, SavedAudio.Store, SavedAudio.Read) { }
        internal SavedPage(Action openHistory, string watchPath, Func<List<SavedRecord>> read)
        {
            this.watchPath = watchPath; this.read = read;
            var heading = new DockPanel { Margin = new Thickness(0,0,0,16) };
            var readStatus = Surface.Label("");
            readStatus.TextWrapping = TextWrapping.Wrap;
            readStatus.Margin = new Thickness(0,5,0,0);
            SetDock(readStatus,Dock.Bottom); heading.Children.Add(readStatus);
            var reload = Surface.Button(L.T("刷新", "Refresh"), RefreshNow);
            refreshFeedback = new RefreshFeedback(reload,readStatus,L.T("读取 Windows 为各个应用记住的默认音量", "Read the volumes Windows remembers for each app"));
            Surface.Accessible(reload,L.T("刷新默认音量", "Refresh saved volumes"));
            reload.VerticalAlignment = VerticalAlignment.Center;
            SetDock(reload, Dock.Right);
            heading.Children.Add(reload);
            if (openHistory != null) {
                var history = Surface.Button(L.T("查看变动记录", "View volume history"), openHistory);
                history.VerticalAlignment = VerticalAlignment.Center; history.Margin = new Thickness(0,0,8,0);
                SetDock(history, Dock.Right); heading.Children.Add(history);
            }
            heading.Children.Add(Surface.Text(L.T("默认音量", "Saved volumes"), 24, Ink, FontWeights.SemiBold));
            SetDock(heading, Dock.Top);
            Children.Add(heading);

            var content = new DockPanel { Margin = new Thickness(20, 18, 20, 16) };
            var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            devices.DisplayMemberPath = "Label";
            devices.MinWidth = 145;
            devices.MaxWidth = 235;
            devices.MinHeight = 32;
            devices.VerticalContentAlignment = VerticalAlignment.Center;
            devices.SelectionChanged += delegate { if (!bindingChoices) BindRows(); };
            filters.Children.Add(Filter(L.T("设备", "Device"), devices));
            search.Width = 175;
            search.MinHeight = 32;
            search.ToolTip = L.T("输入应用名称、路径或设备名称", "Search by app name, path or device name");
            search.TextChanged += delegate { BindRows(); };
            filters.Children.Add(Filter(L.T("搜索", "Search"), search));
            SetDock(filters, Dock.Top);
            content.Children.Add(filters);

            feedback.TextWrapping = TextWrapping.Wrap;
            feedback.Visibility = Visibility.Collapsed;
            feedback.Margin = new Thickness(0, 0, 0, 12);
            SetDock(feedback, Dock.Top);
            content.Children.Add(feedback);
            count.Margin = new Thickness(0, 12, 0, 0);

            ConfigureTable();
            table.ItemsSource = visible;
            var results = new Grid();
            results.Children.Add(table);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.VerticalAlignment = VerticalAlignment.Center;
            empty.TextAlignment = TextAlignment.Center;
            empty.TextWrapping = TextWrapping.Wrap;
            empty.Margin = new Thickness(20, 34, 20, 0);
            results.Children.Add(empty);
            content.Children.Add(new BackTop(results, table, count));
            Children.Add(Surface.Card(content));
            mergeChanges.Tick += delegate { mergeChanges.Stop(); ReadLatest(); };
            Loaded += delegate { UpdateWatching(); };
            IsVisibleChanged += delegate { UpdateWatching(); };
            Unloaded += delegate { StopWatching(); };
        }

        private static FrameworkElement Filter(string caption, Control control)
        {
            var group = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 8) };
            var label = Surface.Text(caption, 14, Secondary, FontWeights.Normal);
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(0, 0, 8, 0);
            group.Children.Add(label);
            AutomationProperties.SetName(control, caption);
            group.Children.Add(control);
            return group;
        }

        private void ConfigureTable()
        {
            TableSurface.Configure(table, true);
            table.AutoGenerateColumns = false;
            table.IsReadOnly = true;
            table.CanUserAddRows = false;
            table.CanUserDeleteRows = false;
            table.CanUserResizeRows = false;
            table.CanUserReorderColumns = false;
            table.SelectionMode = DataGridSelectionMode.Single;
            table.SelectionUnit = DataGridSelectionUnit.FullRow;
            table.MinHeight = 95;
            AutomationProperties.SetName(table, L.T("默认音量列表", "Saved volumes"));
            table.Columns.Add(TableSurface.Column(L.T("应用", "App"), "App", TableSurface.Star(1.05), 144, "RecordLabel"));
            table.Columns.Add(TableSurface.Column(L.T("输出设备", "Output device"), "Device", TableSurface.Star(1.25), 152));
            table.Columns.Add(TableSurface.Column(L.T("主音量", "Master volume"), "Master", new DataGridLength(L.English ? 114 : 84), L.English ? 109 : 78));
            table.Columns.Add(TableSurface.Column(L.T("左 / 右声道", "Left / right"), "Channels", new DataGridLength(132), 120));
            var open = new FrameworkElementFactory(typeof(Button));
            open.SetValue(ContentControl.ContentProperty, L.T("详情", "Details"));
            open.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            open.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);
            open.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 8, 0, 0));
            open.SetValue(FrameworkElement.MinHeightProperty, 30.0);
            open.SetValue(Control.FontSizeProperty, 14.0);
            open.SetValue(Control.ForegroundProperty, Surface.Brush(Surface.Accent));
            open.SetValue(Control.BackgroundProperty, Brushes.Transparent);
            open.SetValue(Control.BorderThicknessProperty, new Thickness(0));
            open.SetValue(Control.PaddingProperty, new Thickness(6, 0, 6, 0));
            open.SetValue(FrameworkElement.ToolTipProperty, L.T("查看这个应用在该设备上的默认音量与静音设置", "View the saved volume and mute settings for this app on this device"));
            open.SetValue(AutomationProperties.NameProperty, L.T("查看记录详情", "View entry details"));
            open.AddHandler(Button.ClickEvent, new RoutedEventHandler(delegate(object sender, RoutedEventArgs args) {
                var item = ((Button)sender).DataContext as Entry;
                if (item != null) ShowDetails(item);
                args.Handled = true;
            }));
            table.Columns.Add(new DataGridTemplateColumn {
                Header = L.T("操作", "Action"), Width = L.English ? 80 : 68, CanUserSort = false,
                CellTemplate = new DataTemplate { VisualTree = open }
            });
            table.PreviewKeyDown += delegate(object sender, KeyEventArgs args) {
                if (args.Key == Key.Enter && !(Keyboard.FocusedElement is Button) && table.SelectedItem is Entry) {
                    args.Handled = true;
                    ShowDetails((Entry)table.SelectedItem);
                }
            };
        }

        private void UpdateWatching()
        {
            if (!IsLoaded || !IsVisible) { StopWatching(); return; }
            if (watching) return;
            watching = true;
            int active = generation;
            try {
                watcher = new SavedStoreWatcher(watchPath, delegate {
                    if (Interlocked.Exchange(ref dispatchPending, 1) != 0) return;
                    Dispatcher.BeginInvoke(new Action(delegate {
                        Interlocked.Exchange(ref dispatchPending, 0);
                        if (watching && active == generation) mergeChanges.Start();
                    }));
                }, error => Dispatcher.BeginInvoke(new Action(delegate {
                    if (watching && active == generation) SetFeedback(L.T("自动同步暂时不可用。请手动刷新。", "Automatic sync is unavailable. Refresh manually. ") + error.Message, true);
                })));
            } catch (Exception error) {
                SetFeedback(L.T("自动同步暂时不可用。请手动刷新。", "Automatic sync is unavailable. Refresh manually. ") + error.Message, true);
            }
            ReadLatest();
        }

        private void StopWatching()
        {
            if (!watching) return;
            watching = false; generation++; mergeChanges.Stop();
            if (watcher != null) { watcher.Dispose(); watcher = null; }
            loading = pending = false;
        }

        public void Reload()
        {
            SetFeedback(null, false);
            ReadLatest();
        }
        public void RefreshNow()
        {
            if (refreshFeedback.Begin()) Reload();
        }

        private void ReadLatest()
        {
            if (loading || editing) { pending = true; return; }
            int current = generation;
            long manual = refreshFeedback.ActiveRead;
            loading = true;
            if (entries.Count == 0) BindRows();
            var ui = Dispatcher;
            Task.Run(read).ContinueWith(task => {
                if (!ui.HasShutdownStarted) ui.BeginInvoke(new Action(() => FinishRead(task,current,manual)));
            }, TaskScheduler.Default);
        }

        private void FinishRead(Task<List<SavedRecord>> task, int current, long manual)
        {
            try {
                var data = task.GetAwaiter().GetResult();
                if (current != generation) return;
                if (editing) { pending = true; return; }
                if (readError != null) SetFeedback(null, false);
                readError = null;
                UpdateEntries(data);
                if (SyncStatusChanged != null) SyncStatusChanged(DateTime.Now,null);
                if (manual != 0) refreshFeedback.Finish(manual, L.F("已重新读取 {0} 条默认音量记录", "Saved volumes refreshed (entries: {0})", entries.Count));
            } catch (Exception e) {
                if (current != generation) return;
                readError = e.Message;
                if (SyncStatusChanged != null) SyncStatusChanged(null,L.T("读取失败", "Couldn’t read data"));
                SetFeedback(L.T("无法读取 Windows 记住的默认音量。", "Couldn’t read the volumes saved by Windows. ") + e.Message, true);
                if (manual != 0) refreshFeedback.Finish(manual, L.T("刷新失败，无法读取默认音量", "Couldn’t refresh saved volumes"),false);
            } finally {
                if (current == generation) {
                    loading = false;
                    BindRows();
                    if (pending && !editing) { pending = false; mergeChanges.Start(); }
                }
            }
        }

        private void UpdateEntries(List<SavedRecord> records)
        {
            var byId = entries.ToDictionary(e => Tuple.Create(e.Record.Key, e.Record.Identity));
            var groups = records.GroupBy(r => Tuple.Create(r.Name, r.DeviceId)).ToDictionary(g => g.Key, g => g.Count());
            entries.Clear();
            foreach (var record in records.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                           .ThenBy(r => r.DeviceName, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Key, StringComparer.Ordinal)) {
                Entry item;
                if (!byId.TryGetValue(Tuple.Create(record.Key, record.Identity), out item)) item = new Entry();
                item.Update(record, groups[Tuple.Create(record.Name, record.DeviceId)] > 1);
                entries.Add(item);
            }
            var choices = new List<DeviceChoice> { new DeviceChoice { Label = L.T("全部设备", "All devices") } };
            choices.AddRange(entries.GroupBy(r => r.DeviceKey, StringComparer.OrdinalIgnoreCase)
                .Select(g => new DeviceChoice { Id = g.Key, Label = g.First().Device })
                .OrderBy(d => d.Label, StringComparer.CurrentCultureIgnoreCase));
            var existing = devices.ItemsSource as List<DeviceChoice>;
            if (existing != null && existing.Select(d => Tuple.Create(d.Id,d.Label))
                .SequenceEqual(choices.Select(d => Tuple.Create(d.Id,d.Label)))) return;
            var previous = devices.SelectedItem as DeviceChoice;
            bindingChoices = true;
            try {
                devices.ItemsSource = choices;
                devices.SelectedItem = previous == null ? choices[0] :
                    choices.FirstOrDefault(d => String.Equals(d.Id, previous.Id, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
            } finally { bindingChoices = false; }
        }

        internal void FindApplication(string processName)
        {
            if (devices.Items.Count > 0) devices.SelectedIndex = 0;
            search.Text = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processName : processName + ".exe";
        }

        private void BindRows()
        {
            var choice = devices.SelectedItem as DeviceChoice;
            string query = search.Text.Trim();
            var filtered = entries.Where(item =>
                (choice == null || choice.Id == null || String.Equals(item.DeviceKey, choice.Id, StringComparison.OrdinalIgnoreCase)) &&
                (Contains(item.App, query) || Contains(item.Device, query) || Contains(item.Record.Identity, query) ||
                 Contains(item.Record.Key, query) || Contains(item.DeviceKey, query))).ToList();
            var keep = new HashSet<Entry>(filtered);
            for (int i = visible.Count - 1; i >= 0; i--) if (!keep.Contains(visible[i])) visible.RemoveAt(i);
            for (int i = 0; i < filtered.Count; i++) {
                if (i < visible.Count && visible[i] == filtered[i]) continue;
                int old = visible.IndexOf(filtered[i]);
                if (old < 0) visible.Insert(i,filtered[i]); else visible.Move(old,i);
            }
            devices.IsEnabled = entries.Count > 0;
            search.IsEnabled = entries.Count > 0 || (!loading && readError == null);
            empty.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (loading && entries.Count == 0) empty.Text = L.T("正在读取默认音量…", "Reading saved volumes…");
            else if (readError != null) empty.Text = L.T("读取失败，请点击「刷新」重试。", "Couldn’t read saved volumes. Select Refresh to try again.");
            else if (entries.Count == 0) empty.Text = L.T("Windows 还没有记住任何应用的默认音量", "Windows hasn’t saved a volume for any app yet");
            else if (filtered.Count == 0) empty.Text = L.T("没有匹配的记录", "No matching entries");
            count.Text = (loading || readError != null) && entries.Count == 0 ? "" : filtered.Count == entries.Count ?
                L.F("共 {0} 条记录", entries.Count == 1 ? "{0} entry" : "{0} entries", entries.Count) :
                L.F("显示 {0} 条，共 {1} 条", "Showing {0} of {1}", filtered.Count, entries.Count);
        }

        private static bool Contains(string value, string query)
        {
            return value != null && value.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        private void SetFeedback(string message, bool error)
        {
            feedback.Text = message ?? "";
            feedback.Foreground = Surface.Brush(error ? "#A7242D" : "#06754E");
            feedback.Visibility = String.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private static string Display(string value, string fallback)
        {
            return String.IsNullOrWhiteSpace(value) ? fallback : value;
        }

        private static string Percent(double? value)
        {
            return value.HasValue ? value.Value.ToString("0.##", CultureInfo.CurrentCulture) + "%" : "—";
        }

        private void ShowDetails(Entry item)
        {
            var editor = new RecordDialog(item.Record);
            var owner = Window.GetWindow(this);
            if (owner != null) editor.Owner = owner;
            editing = true;
            bool applied;
            try { applied = editor.ShowDialog() == true; }
            finally { editing = false; }
            if (applied || pending) { pending = false; ReadLatest(); }
            if (applied) SetFeedback(editor.ResultMessage, false);
        }

        private sealed class RecordDialog : Window
        {
            private readonly SavedRecord record;
            private readonly TextBox master, left, right;
            private readonly CheckBox muted;
            private readonly TextBlock message;
            private readonly StackPanel footer;
            private bool busy;
            public string ResultMessage { get; private set; }

            public RecordDialog(SavedRecord row)
            {
                record = row;
                Title = L.T("默认音量详情", "Saved volume details");
                Width = Math.Min(620, SystemParameters.WorkArea.Width);
                SizeToContent = SizeToContent.Height;
                MaxHeight = SystemParameters.WorkArea.Height;
                MinWidth = Math.Min(360, Width);
                MinHeight = Math.Min(300, MaxHeight);
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
                ShowInTaskbar = false;
                Background = Surface.Brush(Surface.Panel);
                FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
                FontSize = 14;
                UseLayoutRounding = true;
                var root = new DockPanel();
                Content = new Border { Background = Surface.Brush(Surface.Panel), Padding = new Thickness(24, 22, 24, 18), Child = root };
                footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
                DockPanel.SetDock(footer, Dock.Bottom);
                root.Children.Add(footer);
                var body = new StackPanel();
                root.Children.Add(new BackTop(new ScrollViewer { Content = body, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }));
                var name = Surface.Text(Display(row.Name, L.T("未命名应用", "Unnamed app")), 20, Ink, FontWeights.SemiBold);
                name.TextWrapping = TextWrapping.Wrap;
                name.TextTrimming = TextTrimming.None;
                body.Children.Add(name);
                var info = new Grid { Margin = new Thickness(0, 18, 0, 4) };
                info.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                info.ColumnDefinitions.Add(new ColumnDefinition());
                body.Children.Add(info);
                AddInfo(info, L.T("输出设备", "Output device"), Display(row.DeviceName, L.T("未识别设备名称", "Unknown device name")));
                AddInfo(info, L.T("设备 ID", "Device ID"), Display(row.DeviceId, L.T("未提供", "Not provided")));
                AddInfo(info, L.T("应用路径或名称", "App path or name"), Display(row.AppPath, L.T("未提供", "Not provided")));
                AddInfo(info, L.T("记录编号", "Entry ID"), row.Key);
                int marker = row.Identity.LastIndexOf("%b", StringComparison.OrdinalIgnoreCase);
                if (marker >= 0) AddInfo(info, L.T("音量控制 ID", "Volume control ID"), row.Identity.Substring(marker + 2));

                body.Children.Add(new Border { Height = 1, Background = Surface.Brush(Surface.Divider) });
                var values = new UniformGrid { Columns = 3, Margin = new Thickness(0, 16, 0, 0) };
                body.Children.Add(values);
                master = NumberField(values, L.T("主音量 (%)", "Master volume (%)"), row.Volume);
                left = NumberField(values, L.T("左声道 (%)", "Left channel (%)"), row.Left);
                right = NumberField(values, L.T("右声道 (%)", "Right channel (%)"), row.Right);
                muted = new CheckBox { Content = L.T("静音", "Mute"), IsChecked = row.Muted, IsEnabled = row.CanEdit && row.Muted.HasValue, Margin = new Thickness(0, 12, 0, 10) };
                body.Children.Add(muted);
                if (!row.CanEdit) {
                    var reason = Surface.Label(Display(row.ReadOnlyReason, L.T("这条记录目前只能查看。", "This entry is read-only.")));
                    reason.TextWrapping = TextWrapping.Wrap;
                    body.Children.Add(reason);
                }
                message = Surface.Text("", 14, "#A7242D", FontWeights.Normal);
                message.Visibility = Visibility.Collapsed;
                message.Margin = new Thickness(0, 8, 0, 0);
                message.TextWrapping = TextWrapping.Wrap;
                body.Children.Add(message);

                if (row.CanRestore) {
                    var restore = Surface.Button(L.T("恢复备份", "Restore backup"), ConfirmRestore);
                    footer.Children.Add(restore);
                }
                var cancel = Surface.Button(row.CanEdit ? L.T("取消", "Cancel") : L.T("关闭", "Close"), delegate { DialogResult = false; });
                cancel.IsCancel = true;
                cancel.Margin = new Thickness(8, 0, 0, 0);
                footer.Children.Add(cancel);
                if (row.CanEdit) {
                    var save = Surface.Button(L.T("保存", "Save"), Save);
                    save.SetResourceReference(StyleProperty, "PrimaryButton");
                    save.Margin = new Thickness(8, 0, 0, 0);
                    save.IsDefault = true;
                    footer.Children.Add(save);
                }
                Closing += delegate(object sender, System.ComponentModel.CancelEventArgs args) { args.Cancel = busy; };
            }

            private static void AddInfo(Grid info, string caption, string value)
            {
                int row = info.RowDefinitions.Count;
                info.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var label = Surface.Text(caption, 14, Secondary, FontWeights.Normal);
                label.VerticalAlignment = VerticalAlignment.Top;
                label.Margin = new Thickness(0, 0, 16, 12);
                Grid.SetRow(label, row);
                info.Children.Add(label);

                // Native text selection keeps identifiers copyable, including wrapped lines.
                var data = new TextBox {
                    Text = value, IsReadOnly = true, IsReadOnlyCaretVisible = false, TextWrapping = TextWrapping.Wrap,
                    Style = new Style(typeof(TextBox)), Foreground = Surface.Brush(Ink), Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0), Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Top,
                    VerticalContentAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 0, 12),
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
                };
                AutomationProperties.SetLabeledBy(data, label);
                AutomationProperties.SetName(data, caption);
                Grid.SetRow(data, row);
                Grid.SetColumn(data, 1);
                info.Children.Add(data);
            }

            private TextBox NumberField(Panel columns, string caption, double? value)
            {
                var field = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
                field.Children.Add(Surface.Text(caption, 14, Secondary, FontWeights.Normal));
                var input = new TextBox {
                    Text = value.HasValue ? value.Value.ToString("0.##", CultureInfo.CurrentCulture) : "—",
                    IsReadOnly = !record.CanEdit || !value.HasValue, MinHeight = 32,
                    VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 5, 0, 0)
                };
                AutomationProperties.SetName(input, caption);
                field.Children.Add(input);
                columns.Children.Add(field);
                return input;
            }

            private bool ReadNumber(TextBox input, double? original, string caption, out double value)
            {
                if (original.HasValue && input.Text == original.Value.ToString("0.##", CultureInfo.CurrentCulture)) {
                    value = original.Value;
                    return true;
                }
                if (Double.TryParse(input.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value)
                    && !Double.IsNaN(value) && value >= 0 && value <= 100) return true;
                message.Text = caption + L.T("应为 0 到 100 之间的数字。", " must be a number from 0 to 100.");
                message.Visibility = Visibility.Visible;
                input.Focus();
                input.SelectAll();
                return false;
            }

            private void Save()
            {
                double overall, leftLevel, rightLevel;
                if (busy || !ReadNumber(master, record.Volume, L.T("主音量", "Master volume"), out overall) ||
                    !ReadNumber(left, record.Left, L.T("左声道", "Left channel"), out leftLevel) ||
                    !ReadNumber(right, record.Right, L.T("右声道", "Right channel"), out rightLevel)) return;
                bool mute = muted.IsChecked == true;
                if (record.Volume == overall && record.Left == leftLevel && record.Right == rightLevel && record.Muted == mute) {
                    DialogResult = false;
                    return;
                }
                Commit(() => SavedAudio.Apply(record, overall, leftLevel, rightLevel, mute), L.T("已保存默认音量，并备份了修改前的设置。", "Saved the volume and backed up the previous settings."));
            }

            private void ConfirmRestore()
            {
                if (busy) return;
                string question = L.F("请先完全退出「{0}」。要将它在这台设备上的默认音量和静音设置恢复到上次修改前吗？", "Quit {0} completely first. Restore its previous volume and mute settings on this device?", Display(record.Name, L.T("此应用", "this app")));
                if (MessageBox.Show(this, question, L.T("恢复备份", "Restore backup"), MessageBoxButton.OKCancel,
                    MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK)
                    Commit(() => SavedAudio.Restore(record), L.T("已恢复修改前的音量设置。", "Restored the previous volume settings."));
            }

            private async void Commit(Action action, string success)
            {
                if (busy) return;
                busy = true;
                ((UIElement)Content).IsEnabled = false;
                try {
                    await Task.Run(action);
                    ResultMessage = success;
                    busy = false;
                    DialogResult = true;
                } catch (Exception e) {
                    message.Text = L.T("操作未完成。", "Couldn’t complete the operation. ") + e.Message;
                    message.Visibility = Visibility.Visible;
                    busy = false;
                    ((UIElement)Content).IsEnabled = true;
                    message.BringIntoView();
                }
            }
        }
    }
}
