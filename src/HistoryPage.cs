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
        readonly TextBox search = new TextBox { Width = 170 };
        readonly ComboBox scope = Surface.SelectBox(104);
        readonly TextBlock status = Surface.Label("正在连接音频服务",12), count = Surface.Label("",12);
        readonly TextBlock empty = Surface.Label(""), detail = Surface.Label("",12), feedback = Surface.Label("",12);
        readonly DataGrid table = new DataGrid();
        readonly Button diagnostic, export, clear, summaryTab, detailTab;
        readonly TranslateTransform tabOffset = new TranslateTransform();
        readonly Border tabMark;
        string monitorStatus = "正在连接音频服务";
        bool detailed, busy;

        sealed class Row
        {
            internal readonly AudioChange Event;
            internal Row(AudioChange item) { Event = item; }
            public string Time { get { return Event.Time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture); } }
            public string Date { get { return Event.Time.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); } }
            public string ObjectName { get { return String.IsNullOrWhiteSpace(Event.Application) ? Event.DeviceName :
                Event.Application == "应用会话" ? "未识别应用" : Event.Application; } }
            public string Device { get { return ObjectName == Event.DeviceName ? "" : Event.DeviceName; } }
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
            public string Field
            {
                get
                {
                    if (Event.Field == "通信活动（系统通知）") return "通信活动";
                    if (Event.Field == "应用音量") return "应用主音量";
                    return Event.Field;
                }
            }
            public string Difference { get { return Event.Before + "  →  " + Event.After; } }
            public string Extent
            {
                get
                {
                    if (Event.Count <= 1) return "";
                    string span = Event.Minimum.HasValue && Event.Maximum.HasValue ?
                        Percent(Event.Minimum.Value) + "–" + Percent(Event.Maximum.Value) + " · " : "";
                    return span + Event.Count + " 次变动";
                }
            }
            static string Percent(double value) { return value.ToString("0.######",CultureInfo.InvariantCulture) + "%"; }
            public string Source { get { return Event.Source == "Windows 通知（来源未提供）" ? "Windows 报告了变化，但未说明来源" : Event.Source; } }
            public string SourceLabel { get { return Event.Source == "Windows 通知（来源未提供）" ? "来源未知" : Source; } }
            internal bool Matches(string query, int scope)
            {
                bool app = !String.IsNullOrEmpty(Event.SessionId) && Event.Field != "通信降音" && Event.Field != "通信活动（系统通知）";
                if ((scope == 1 && !app) || (scope == 2 && app)) return false;
                // Only format the fields of thousands of diagnostic rows when there is text to find.
                if (String.IsNullOrWhiteSpace(query)) return true;
                return LiveModel.Matches(query, Event.DeviceName, Event.Application, ObjectName, Field, Event.Field,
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
        internal HistoryPage(ChangeJournal journal)
        {
            this.journal = journal;
            // Match the title rows on the other data pages, including the height of their refresh button.
            var heading = new Border { MinHeight=32, Margin=new Thickness(0,0,0,16),
                Child=Surface.Text("变动记录",24,Surface.Ink,FontWeights.SemiBold) };
            SetDock(heading,Dock.Top); Children.Add(heading);

            var box = new DockPanel { Margin = new Thickness(16) };
            var top = Surface.Columns(Surface.Star(),GridLength.Auto);
            var tabGroup = new Grid { HorizontalAlignment=HorizontalAlignment.Left };
            var tabs = new StackPanel { Orientation=Orientation.Horizontal, Margin=new Thickness(0,0,0,2) };
            summaryTab = Tab(tabs,"普通记录",false);
            detailTab = Tab(tabs,"详细记录",true);
            tabGroup.Children.Add(tabs);
            tabMark = new Border { Name="HistoryTabIndicator", Width=0, Height=2, Background=Surface.Brush(Surface.Accent),
                IsHitTestVisible=false, HorizontalAlignment=HorizontalAlignment.Left, VerticalAlignment=VerticalAlignment.Bottom,
                RenderTransform=tabOffset };
            tabGroup.Children.Add(tabMark);
            // A newly laid-out tab or a DPI change can move the underline without a selection change.
            tabs.SizeChanged += delegate { PositionTabMark(false); };
            tabGroup.Loaded += delegate { PositionTabMark(false); };
            Surface.Put(top,tabGroup,0);
            diagnostic = Surface.Button("开启详细记录",ToggleDiagnostic);
            diagnostic.SetResourceReference(StyleProperty,"DangerButton");
            diagnostic.VerticalAlignment = VerticalAlignment.Center; Surface.Put(top,diagnostic,1);
            var tabLine = new Border { Child=top, BorderThickness=new Thickness(0,0,0,1), BorderBrush=Surface.Brush(Surface.Divider),
                Padding=new Thickness(0,0,0,4) }; SetDock(tabLine,Dock.Top); box.Children.Add(tabLine);

            var toolbar = new WrapPanel { Margin = new Thickness(0,12,0,8) };
            scope.ItemsSource = new[] { "全部", "应用", "设备 / 系统" }; scope.SelectedIndex = 0;
            Surface.Accessible(scope,"筛选应用或设备记录"); Tool(toolbar,scope);
            Surface.Accessible(search,"搜索变动记录"); search.ToolTip = "搜索设备名、应用名、声道、程序编号或音量";
            Tool(toolbar,Surface.SearchBox(search,"搜索设备、应用或声道"));
            export = Surface.Button("导出全部…",ExportAll); export.ToolTip="将全部普通记录和详细记录导出为 CSV，包括筛选后隐藏的记录";
            clear = Surface.Button("清空全部…",ClearAll); clear.ToolTip="删除本机保存的全部普通记录和详细记录";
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
            table.Columns.Add(TableSurface.Column("开始时间", "Time", 119, 119, "Date", "Interval"));
            table.Columns.Add(TableSurface.Column("应用 / 设备", "ObjectName", TableSurface.Star(2.1), 157, "Device", "Target"));
            table.Columns.Add(TableSurface.Column("变动项目", "Field", TableSurface.Star(.9), 84));
            table.Columns.Add(TableSurface.Column("之前 → 之后", "Difference", TableSurface.Star(1.35), 146, "Extent"));
            table.Columns.Add(TableSurface.Column("来源", "SourceLabel", TableSurface.Star(.95), 110, tooltip: "Source"));
            Surface.Accessible(table,"变动记录列表");
        }
        void ShowSelection()
        {
            var current = table.SelectedItem as Row;
            detail.Visibility = current == null ? Visibility.Collapsed : Visibility.Visible;
            if (current != null) detail.Text = current.Interval + "  ·  " + (current.Event.IsCapture ? "录音 · " : "播放 · ") +
                current.Target.Replace("\n"," / ") + (current.Event.ProcessId > 0 ? "  ·  程序编号（PID）" + current.Event.ProcessId : "") + "  ·  " + current.Source;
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
            string mode = journal.DetailedEnabled ? "停止详细记录" : "开启详细记录";
            diagnostic.Content=mode; Surface.Accessible(diagnostic,mode);
        }
        void ToggleDiagnostic()
        {
            if (journal.DetailedEnabled) {
                journal.SetDetailed(false); UpdateMode(); Sync(); Note("已停止详细记录，之前记下的变化仍可查看和导出。"); return;
            }
            string body="如果开麦时音乐会突然变小，可以先开启详细记录，再试一次。Windows 每报告一次音量、声道或静音变化，SoundDesk 都会额外记录一条。记录包含变化时间和前后数值，不采集音频内容。\n\n" +
                "一次调节可能产生数百条记录，占用本机空间。最多保留最近 " + ChangeJournal.DetailLimit.ToString("N0") +
                " 条详细记录，超出后会删除最早的记录。切到其他页面也会继续记录。排查完后点「停止详细记录」即可。\n\n" +
                "普通记录仍会合并显示。详细记录会分别保留主音量和各声道的实际变化。退出 SoundDesk 会停止详细记录，下次打开时默认关闭。之前的记录可继续查看、导出，也可用「清空全部」删除。";
            if (!Confirm("开启详细记录？",body,"开始记录")) return;
            journal.SetDetailed(true); SelectView(true); Note("已开启详细记录，接下来的变化会逐条记下。");
        }
        async void ExportAll()
        {
            if (busy) return;
            var picker = new Microsoft.Win32.SaveFileDialog { Filter="CSV 表格 (*.csv)|*.csv",DefaultExt=".csv",AddExtension=true,
                FileName="SoundDesk-变动记录-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"),Title="导出全部变动记录" };
            if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
            string path=picker.FileName;
            SetBusy(true); Note("正在导出全部记录…");
            try {
                string result=await Task.Run(delegate {
                    List<AudioChange> summaries, details;
                    journal.ReadBoth(out summaries,out details);
                    HistoryExport.WriteCsv(path,summaries,details);
                    return "已将 " + summaries.Count + " 条普通记录和 " + details.Count + " 条详细记录导出到 " + Path.GetFileName(path) + "。";
                });
                Note(result);
            } catch (Exception ex) { Note("导出失败。" + ex.Message,true); }
            finally { SetBusy(false); Sync(); }
        }
        async void ClearAll()
        {
            if (busy || !Confirm("清空全部变动记录？","普通记录和详细记录会一起删除，包括筛选后隐藏的记录。本机的记录文件也会删除。已经导出的文件仍可查看。\n\n此操作无法撤销。如需保留记录，请先取消并选择「导出全部」。之后的音量变化会继续记录。","清空全部")) return;
            SetBusy(true);
            try { await Task.Run(() => journal.Clear()); Note("已清空普通记录和详细记录，并删除了本机的记录文件。"); }
            catch (Exception ex) { Note("清空未完成。" + ex.Message,true); }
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
            var cancel=Surface.Button("取消",() => dialog.DialogResult=false); cancel.IsCancel=true; actions.Children.Add(cancel);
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
                else SyncStatusChanged(null,"记录存储异常");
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
            status.Text = journal.Error == null ? monitorStatus : monitorStatus+" · 记录保存失败。"+journal.Error;
            status.ToolTip=status.Text;
            int shown=table.Items.Count; string unit=detailed ? " 条详细记录" : " 条普通记录";
            count.Text=(shown==rows.Count ? shown.ToString() : shown+" / "+rows.Count)+unit;
            bool any=journal.HasEntries;
            export.IsEnabled=!busy && any;
            clear.IsEnabled=!busy;
            empty.Visibility=shown==0 ? Visibility.Visible : Visibility.Collapsed;
            empty.Text=rows.Count>0 ? "没有符合筛选条件的记录" :
                detailed ? (journal.DetailedEnabled ? "已开启详细记录，等待下一次音量变化" : "暂无详细记录，开启后会逐条记下新的变化") :
                "等待第一次音量变化";
        }
    }
}
