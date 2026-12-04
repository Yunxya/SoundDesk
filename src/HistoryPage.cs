using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace SoundDesk
{
    internal sealed class HistoryPage : DockPanel
    {
        internal event Action<DateTime?,string> SyncStatusChanged;
        readonly ChangeJournal journal;
        readonly RowCollection rows = new RowCollection();
        readonly ICollectionView view;
        readonly TextBox search = new TextBox { Width = L.English ? 218 : 170 };
        readonly ComboBox scope = Surface.SelectBox(L.English ? 148 : 104);
        readonly TextBlock status = Surface.Label(L.T("正在连接音频服务", "Connecting to the Windows audio service"),12), count = Surface.Label("",12);
        readonly TextBlock empty = Surface.Label(""), detail = Surface.Label("",12), feedback = Surface.Label("",12);
        readonly DataGrid table = new DataGrid();
        readonly Button diagnostic, export, clear, summaryTab, detailTab;
        readonly TranslateTransform tabOffset = new TranslateTransform();
        readonly Border tabMark;
        string monitorStatus = L.T("正在连接音频服务", "Connecting to the Windows audio service");
        bool detailed, busy;

        sealed class Row
        {
            internal readonly AudioChange Event;
            internal Row(AudioChange item) { Event = item; }
            public string Time { get { return Event.Time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture); } }
            public string Date { get { return Event.Time.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); } }
            public string ObjectName { get { return String.IsNullOrWhiteSpace(Event.Application) ? Event.DeviceLabel(L.English) :
                !L.English && Event.Application == "应用会话" && (Event.Labels == AudioChange.GeneratedLabel.None ||
                    (Event.Labels & AudioChange.GeneratedLabel.UnknownApp) != 0) ? "未识别应用" : Event.ApplicationLabel(L.English); } }
            public string Device { get { return ObjectName == Event.DeviceLabel(L.English) ? "" : Event.DeviceLabel(L.English); } }
            public string Interval
            {
                get
                {
                    string start = Date + " " + Time;
                    if (Event.Count <= 1) return start;
                    string end = Event.EndTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    return start == end ? start : start + " → " + end;
                }
            }
            public string Target { get { return String.IsNullOrEmpty(Device) ? ObjectName : ObjectName + "\n" + Device; } }
            public string Field { get { return Event.FieldLabel(L.English); } }
            public string Difference { get { return AudioChange.ReadingText(Event.Before,L.English) + "  →  " + AudioChange.ReadingText(Event.After,L.English); } }
            public string Extent
            {
                get
                {
                    if (Event.Count <= 1) return "";
                    string span = Event.Minimum.HasValue && Event.Maximum.HasValue ?
                        Percent(Event.Minimum.Value) + "–" + Percent(Event.Maximum.Value) + " · " : "";
                    return span + L.F("{0} 次变动", "{0} changes", Event.Count);
                }
            }
            static string Percent(double value) { return value.ToString("0.######",CultureInfo.InvariantCulture) + "%"; }
            public string Source { get { return Event.Source == "Windows 通知（来源未提供）" ? L.T("Windows 报告了变化，但未说明来源", "Windows reported the change without identifying its source") : Event.SourceText(L.English); } }
            public string SourceLabel
            {
                get {
                    if (Event.Source == "Windows 通知（来源未提供）") return L.T("来源未知", "Unknown source");
                    if (L.English && Event.Source == "Windows 通信策略") return "Windows policy";
                    return Source;
                }
            }
            internal bool Matches(string query, int scope)
            {
                bool app = !String.IsNullOrEmpty(Event.SessionId) && Event.Field != "通信降音" && Event.Field != "通信活动（系统通知）";
                if ((scope == 1 && !app) || (scope == 2 && app)) return false;
                // Only format the fields of thousands of diagnostic rows when there is text to find.
                if (String.IsNullOrWhiteSpace(query)) return true;
                return LiveModel.Matches(query, Device, Event.DeviceName, Event.Application, ObjectName, Field, Event.Field,
                    Source, SourceLabel, Event.Source, Difference, Extent, Event.ProcessId.ToString());
            }
        }

        sealed class RowCollection : ObservableCollection<Row>
        {
            internal void ResetTo(IEnumerable<AudioChange> items)
            {
                Items.Clear();
                foreach (var item in items) Items.Add(new Row(item));
                OnPropertyChanged(new PropertyChangedEventArgs("Count"));
                OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
                OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
            }
        }
        internal bool ShowingDetails { get { return detailed; } }

        internal HistoryPage(ChangeJournal journal, bool showDetails = false)
        {
            this.journal = journal;
            detailed = showDetails;
            // Match the title rows on the other data pages, including the height of their refresh button.
            var heading = new Border { MinHeight=32, Margin=new Thickness(0,0,0,16),
                Child=Surface.Text(L.T("变动记录", "Volume history"),24,Surface.Ink,FontWeights.SemiBold) };
            SetDock(heading,Dock.Top); Children.Add(heading);

            var box = new DockPanel { Margin = new Thickness(16) };
            var top = Surface.Columns(Surface.Star(),GridLength.Auto);
            var tabGroup = new Grid { HorizontalAlignment=HorizontalAlignment.Left };
            var tabs = new StackPanel { Orientation=Orientation.Horizontal, Margin=new Thickness(0,0,0,2) };
            summaryTab = Tab(tabs,L.T("普通记录", "Summary"),false);
            detailTab = Tab(tabs,L.T("详细记录", "Details"),true);
            tabGroup.Children.Add(tabs);
            tabMark = new Border { Name="HistoryTabIndicator", Width=0, Height=2, Background=Surface.Brush(Surface.Accent),
                IsHitTestVisible=false, HorizontalAlignment=HorizontalAlignment.Left, VerticalAlignment=VerticalAlignment.Bottom,
                RenderTransform=tabOffset };
            tabGroup.Children.Add(tabMark);
            // A newly laid-out tab or a DPI change can move the underline without a selection change.
            tabs.SizeChanged += delegate { PositionTabMark(false); };
            tabGroup.Loaded += delegate { PositionTabMark(false); };
            Surface.Put(top,tabGroup,0);
            diagnostic = Surface.Button(L.T("开启详细记录", "Start detailed logging"),ToggleDiagnostic);
            diagnostic.SetResourceReference(StyleProperty,"DangerButton");
            diagnostic.VerticalAlignment = VerticalAlignment.Center; Surface.Put(top,diagnostic,1);
            var tabLine = new Border { Child=top, BorderThickness=new Thickness(0,0,0,1), BorderBrush=Surface.Brush(Surface.Divider),
                Padding=new Thickness(0,0,0,4) }; SetDock(tabLine,Dock.Top); box.Children.Add(tabLine);

            var toolbar = new WrapPanel { Margin = new Thickness(0,12,0,8) };
            scope.ItemsSource = new[] { L.T("全部", "All"), L.T("应用", "Apps"), L.T("设备 / 系统", "Devices / system") }; scope.SelectedIndex = 0;
            Surface.Accessible(scope,L.T("筛选应用或设备记录", "Filter history by app or device")); Tool(toolbar,scope);
            Surface.Accessible(search,L.T("搜索变动记录", "Search volume history")); search.ToolTip = L.T("搜索设备名、应用名、声道、程序编号或音量", "Search by device, app, channel, process ID or volume");
            Tool(toolbar,Surface.SearchBox(search,L.T("搜索设备、应用或声道", "Search history")));
            export = Surface.Button(L.T("导出全部…", "Export all…"),ExportAll); export.ToolTip=L.T("将全部普通记录和详细记录导出为 CSV，包括筛选后隐藏的记录", "Export summary and detailed entries to CSV, including entries hidden by filters");
            clear = Surface.Button(L.T("清空全部…", "Clear all…"),ClearAll); clear.ToolTip=L.T("删除本机保存的全部普通记录和详细记录", "Delete all summary and detailed entries saved on this PC");
            Tool(toolbar,export); Tool(toolbar,clear); SetDock(toolbar,Dock.Top); box.Children.Add(toolbar);

            var foot = new StackPanel { Margin = new Thickness(0,8,0,0), VerticalAlignment = VerticalAlignment.Bottom };
            foreach (var text in new[]{feedback,detail}) {
                text.TextWrapping = TextWrapping.Wrap; text.Margin = new Thickness(0,0,0,6);
                text.Visibility=Visibility.Collapsed; foot.Children.Add(text);
            }
            status.TextWrapping = TextWrapping.Wrap; foot.Children.Add(status);
            count.VerticalAlignment = VerticalAlignment.Bottom;
            count.Margin = new Thickness(8,8,0,0);
            ConfigureTable();
            var center = new Grid(); center.Children.Add(table);
            empty.TextAlignment = TextAlignment.Center; empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.IsHitTestVisible=false; empty.TextWrapping = TextWrapping.Wrap; empty.Margin = new Thickness(16); center.Children.Add(empty);
            box.Children.Add(new BackTop(center, table, foot, count)); Children.Add(Surface.Card(box));
            view = CollectionViewSource.GetDefaultView(rows); table.ItemsSource = view;
            view.Filter = item => ((Row)item).Matches(search.Text,scope.SelectedIndex);
            search.TextChanged += delegate { Filter(); }; scope.SelectionChanged += delegate { Filter(); };
            table.SelectionChanged += delegate { ShowSelection(); };
            UpdateMode();
        }
        Button Tab(Panel tabs, string caption, bool showDetails)
        {
            var button=Surface.Button(caption,() => SelectView(showDetails));
            button.Padding=new Thickness(10,4,10,4); button.BorderThickness=new Thickness(0); button.Background=Brushes.Transparent;
            button.Margin=new Thickness(0,0,8,0); tabs.Children.Add(button);
            return button;
        }
        void PositionTabMark(bool animate)
        {
            var tab=detailed ? detailTab : summaryTab;
            if (tab.ActualWidth <= 0 || !tab.IsVisible) return;
            double target=tab.TranslatePoint(new Point(),(Grid)tabMark.Parent).X;
            double from=tabOffset.X;
            tabMark.Width=tab.ActualWidth;
            if (!animate && Math.Abs((double)tabOffset.GetAnimationBaseValue(TranslateTransform.XProperty)-target) < .01) return;
            tabOffset.BeginAnimation(TranslateTransform.XProperty,null);
            tabOffset.X=target;
            if (animate && Math.Abs(from-target) > .5 && Surface.AllowsMotion(tab))
                tabOffset.BeginAnimation(TranslateTransform.XProperty,Surface.Tween(from,target,200));
        }
        static void Tool(Panel panel, FrameworkElement item)
        {
            item.Margin = new Thickness(0,0,8,4); item.VerticalAlignment=VerticalAlignment.Center; panel.Children.Add(item);
        }
        void ConfigureTable()
        {
            table.IsReadOnly = true; table.AutoGenerateColumns = false; table.CanUserAddRows = false; table.CanUserDeleteRows = false;
            table.CanUserResizeRows = false; table.CanUserReorderColumns = false;
            table.SelectionMode = DataGridSelectionMode.Single;
            TableSurface.Configure(table, true);
            table.Columns.Add(TableSurface.Column(L.T("开始时间", "Start time"), "Time", 119, 119, "Date", "Interval"));
            table.Columns.Add(TableSurface.Column(L.T("应用 / 设备", "App / device"), "ObjectName", TableSurface.Star(2.1), 157, "Device", "Target"));
            table.Columns.Add(TableSurface.Column(L.T("变动项目", "Change"), "Field", TableSurface.Star(.9), 84));
            table.Columns.Add(TableSurface.Column(L.T("之前 → 之后", "Before → After"), "Difference", TableSurface.Star(1.35), 146, "Extent"));
            table.Columns.Add(TableSurface.Column(L.T("来源", "Source"), "SourceLabel", TableSurface.Star(.95), 110, tooltip: "Source"));
            Surface.Accessible(table,L.T("变动记录列表", "Volume history list"));
        }
        void ShowSelection()
        {
            var current = table.SelectedItem as Row;
            detail.Visibility = current == null ? Visibility.Collapsed : Visibility.Visible;
            if (current != null) detail.Text = current.Interval + "  ·  " + (current.Event.IsCapture ? L.T("录音 · ", "Recording · ") : L.T("播放 · ", "Playback · ")) +
                current.Target.Replace("\n"," / ") + (current.Event.ProcessId > 0 ? L.T("  ·  程序编号（PID）", "  ·  PID ") + current.Event.ProcessId : "") + "  ·  " + current.Source;
        }
        void SelectView(bool showDetails)
        {
            if (detailed != showDetails) {
                detailed=showDetails;
                PositionTabMark(true);
                rows.ResetTo(ReadHistory());
            }
            UpdateMode(); UpdateFooter();
        }
        void UpdateMode()
        {
            summaryTab.Foreground = Surface.Brush(detailed ? Surface.Muted : Surface.Accent);
            detailTab.Foreground = Surface.Brush(detailed ? Surface.Accent : Surface.Muted);
            summaryTab.FontWeight=detailed ? FontWeights.Normal : FontWeights.SemiBold;
            detailTab.FontWeight=detailed ? FontWeights.SemiBold : FontWeights.Normal;
            string mode = journal.DetailedEnabled ? L.T("停止详细记录", "Stop detailed logging") : L.T("开启详细记录", "Start detailed logging");
            diagnostic.Content=mode; Surface.Accessible(diagnostic,mode);
        }
        void ToggleDiagnostic()
        {
            if (journal.DetailedEnabled) {
                journal.SetDetailed(false); UpdateMode(); Sync(); Note(L.T("已停止详细记录，之前记下的变化仍可查看和导出。", "Detailed logging stopped. You can still view or export existing entries.")); return;
            }
            string body=L.F("如果开麦时音乐会突然变小，可以先开启详细记录，再试一次。Windows 每报告一次音量、声道或静音变化，SoundDesk 都会额外记录一条。记录包含变化时间和前后数值，不采集音频内容。\n\n" +
                "一次调节可能产生数百条记录，占用本机空间。最多保留最近 {0:N0} 条详细记录，超出后会删除最早的记录。切到其他页面也会继续记录。排查完后点「停止详细记录」即可。\n\n" +
                "普通记录仍会合并显示。详细记录会分别保留主音量和各声道的实际变化。退出 SoundDesk 会停止详细记录，下次打开时默认关闭。之前的记录可继续查看、导出，也可用「清空全部」删除。",
                "If your music gets quieter when the microphone turns on, start detailed logging and try again. SoundDesk logs the time and values for each volume, channel or mute change reported by Windows. It does not record audio.\n\n" +
                "One adjustment can generate hundreds of entries. The latest {0:N0} detailed entries are kept on this PC. Logging continues on other pages until you select Stop detailed logging or exit SoundDesk.\n\n" +
                "The summary still groups changes. The detailed log lists master volume and channel changes separately. Logging starts switched off each time you open SoundDesk. You can view or export past entries, or remove them with Clear all.", ChangeJournal.DetailLimit);
            if (!Confirm(L.T("开启详细记录？", "Start detailed logging?"),body,L.T("开始记录", "Start logging"))) return;
            journal.SetDetailed(true); SelectView(true); Note(L.T("已开启详细记录，接下来的变化会逐条记下。", "Detailed logging is on. Each new change will be recorded."));
        }
        async void ExportAll()
        {
            if (busy) return;
            var picker = new Microsoft.Win32.SaveFileDialog { Filter=L.T("CSV 表格 (*.csv)|*.csv", "CSV files (*.csv)|*.csv"),DefaultExt=".csv",AddExtension=true,
                FileName=L.T("SoundDesk-变动记录-", "SoundDesk-volume-history-")+DateTime.Now.ToString("yyyyMMdd-HHmmss"),Title=L.T("导出全部变动记录", "Export all volume history") };
            if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
            string path=picker.FileName;
            bool english = L.English;
            SetBusy(true); Note(L.T("正在导出全部记录…", "Exporting all entries…"));
            try {
                string result=await Task.Run(delegate {
                    List<AudioChange> summaries, details;
                    journal.ReadBoth(out summaries,out details);
                    HistoryExport.WriteCsv(path,summaries,details,english);
                    return L.F("已将 {0} 条普通记录和 {1} 条详细记录导出到 {2}。", "Exported to {2} (summary: {0}, detailed: {1}).",
                        summaries.Count, details.Count, Path.GetFileName(path));
                });
                Note(result);
            } catch (Exception ex) { Note(L.T("导出失败。", "Export failed. ") + ex.Message,true); }
            finally { SetBusy(false); Sync(); }
        }
        async void ClearAll()
        {
            if (busy || !Confirm(L.T("清空全部变动记录？", "Clear all volume history?"),L.T("普通记录和详细记录会一起删除，包括筛选后隐藏的记录。本机的记录文件也会删除。已经导出的文件仍可查看。\n\n此操作无法撤销。如需保留记录，请先取消并选择「导出全部」。之后的音量变化会继续记录。", "This deletes all summary and detailed entries, including entries hidden by filters, and removes the local history file. Previously exported files are kept.\n\nThis cannot be undone. To keep a copy, cancel and choose Export all first. New volume changes will continue to be recorded."),L.T("清空全部", "Clear all"))) return;
            SetBusy(true);
            try { await Task.Run(() => journal.Clear()); Note(L.T("已清空普通记录和详细记录，并删除了本机的记录文件。", "All summary and detailed entries were cleared and the local history file was deleted.")); }
            catch (Exception ex) { Note(L.T("清空未完成。", "Couldn’t clear history. ") + ex.Message,true); }
            finally { SetBusy(false); Sync(); }
        }
        bool Confirm(string title,string body,string accept)
        {
            var owner=Window.GetWindow(this);
            var dialog=new Window { Title=title, Owner=owner, ShowInTaskbar=false, WindowStartupLocation=WindowStartupLocation.CenterOwner,
                ResizeMode=ResizeMode.NoResize, Width=Math.Min(464,SystemParameters.WorkArea.Width), SizeToContent=SizeToContent.Height,
                MaxHeight=SystemParameters.WorkArea.Height, Background=Surface.Brush(Surface.Panel), FontFamily=FontFamilyFrom(owner), FontSize=14 };
            var panel=new DockPanel { Margin=new Thickness(24) };
            var heading=Surface.Text(title,20,Surface.Ink,FontWeights.SemiBold); DockPanel.SetDock(heading,Dock.Top); panel.Children.Add(heading);
            var actions=new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right, Margin=new Thickness(0,20,0,0) };
            var cancel=Surface.Button(L.T("取消", "Cancel"),() => dialog.DialogResult=false); cancel.IsCancel=true; actions.Children.Add(cancel);
            var confirm=Surface.Button(accept,() => dialog.DialogResult=true); confirm.Margin=new Thickness(8,0,0,0);
            confirm.SetResourceReference(StyleProperty,"DangerButton"); actions.Children.Add(confirm); DockPanel.SetDock(actions,Dock.Bottom); panel.Children.Add(actions);
            var explanation=Surface.Label(body); explanation.TextWrapping=TextWrapping.Wrap; explanation.LineHeight=22; explanation.Margin=new Thickness(0,12,0,0);
            panel.Children.Add(new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                Content=explanation, Focusable=false });
            dialog.Content=new Border { Background=Surface.Brush(Surface.Panel), Child=panel };
            dialog.Loaded += delegate { cancel.Focus(); }; return dialog.ShowDialog() == true;
        }
        static FontFamily FontFamilyFrom(Window owner)
        {
            return owner == null ? new FontFamily("Microsoft YaHei UI, Segoe UI") : owner.FontFamily;
        }
        void Note(string value,bool error=false)
        {
            feedback.Text=value; feedback.Visibility=Visibility.Visible;
            feedback.Foreground=Surface.Brush(error ? "#A7242D" : Surface.Muted);
        }
        void SetBusy(bool value) { busy=value; diagnostic.IsEnabled=!value; UpdateFooter(); }
        internal void SetStatus(string value) { monitorStatus=value; UpdateFooter(); }
        List<AudioChange> ReadHistory()
        {
            var data=journal.Read(detailed);
            if (SyncStatusChanged != null) {
                if (journal.Error == null) SyncStatusChanged(DateTime.Now,null);
                else SyncStatusChanged(null,L.T("记录存储异常", "History storage error"));
            }
            return data;
        }
        internal void Sync()
        {
            if (busy) return;
            var data=ReadHistory();
            var current=table.SelectedItem as Row;
            int added=0;
            if (rows.Count>0) while (added<data.Count && data[added].EntryId>rows[0].Event.EntryId) added++;
            if (rows.Count==0 && data.Count==0) { UpdateFooter(); return; }
            if (rows.Count==0 || data.Count==0 || added>64 || added==data.Count ||
                rows[0].Event.EntryId!=data[added].EntryId) rows.ResetTo(data);
            else
            {
                // Entry IDs are ordered by action start. New microsteps can still
                // replace existing summary rows well below a different active device.
                int shared=data.Count-added;
                while (rows.Count>shared) rows.RemoveAt(rows.Count-1);
                for (int i=0; !detailed && i<rows.Count; i++)
                    if (!ReferenceEquals(rows[i].Event,data[added+i])) rows[i]=new Row(data[added+i]);
                for (int i=added-1;i>=0;i--) rows.Insert(0,new Row(data[i]));
            }
            if (current!=null && !ReferenceEquals(current,table.SelectedItem))
                table.SelectedItem=rows.FirstOrDefault(row=>row.Event.EntryId==current.Event.EntryId && row.Matches(search.Text,scope.SelectedIndex));
            UpdateFooter();
        }
        void Filter() { view.Refresh(); UpdateFooter(); }
        void UpdateFooter()
        {
            status.Text = journal.Error == null ? monitorStatus : monitorStatus+L.T(" · 记录保存失败。", " · Couldn’t save history. ")+journal.Error;
            status.ToolTip=status.Text;
            int shown=table.Items.Count;
            string unit=detailed ? L.T(" 条详细记录", rows.Count == 1 ? " detailed entry" : " detailed entries") :
                L.T(" 条普通记录", rows.Count == 1 ? " summary entry" : " summary entries");
            count.Text=(shown==rows.Count ? shown.ToString() : shown+" / "+rows.Count)+unit;
            bool any=journal.HasEntries;
            export.IsEnabled=!busy && any;
            clear.IsEnabled=!busy;
            empty.Visibility=shown==0 ? Visibility.Visible : Visibility.Collapsed;
            empty.Text=rows.Count>0 ? L.T("没有符合筛选条件的记录", "No entries match these filters") :
                detailed ? (journal.DetailedEnabled ? L.T("已开启详细记录，等待下一次音量变化", "Detailed logging is on. Waiting for the next volume change.") : L.T("暂无详细记录，开启后会逐条记下新的变化", "No detailed entries yet. Start detailed logging to capture each change.")) :
                L.T("等待第一次音量变化", "Waiting for the first volume change");
        }
    }
}
