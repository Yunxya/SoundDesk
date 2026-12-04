using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace SoundDesk
{
    internal sealed class InventoryPage : DockPanel
    {
        internal event Action<DateTime?,string> SyncStatusChanged;
        readonly Action<string,string> openTarget;
        readonly Func<List<InventoryRow>> readRows;
        readonly ComboBox direction = Surface.SelectBox(), kind = Surface.SelectBox();
        readonly TextBox search = new TextBox();
        readonly TextBlock notice = Surface.Label(""), count = Surface.Label(""), updated = Surface.Label("");
        readonly DataGrid table = new DataGrid();
        readonly Button refresh;
        readonly RefreshFeedback refreshFeedback;
        internal bool IsReading { get { return loading; } }
        readonly Button saveProfile, loadProfile;
        readonly Button toggleGroups;
        readonly Dictionary<string,DeviceGroup> deviceGroups = new Dictionary<string,DeviceGroup>();
        readonly Dictionary<string,DeviceGroup> searchGroups = new Dictionary<string,DeviceGroup>();
        List<DeviceGroup> shownGroups = new List<DeviceGroup>();
        string searchTerm = "";
        bool changingAll;
        readonly TextBlock profileFeedback = Surface.Label("");
        List<InventoryRow> rows = new List<InventoryRow>();
        bool loading, refreshAgain;
        string failure;
        DateTime? lastRead;

        internal InventoryPage(Action<string> openDevice) : this((device,session) => openDevice(device)) { }

        internal InventoryPage(Action<string,string> openTarget) : this(openTarget,DeviceInventory.Read) { }

        internal InventoryPage(Action<string,string> openTarget, Func<List<InventoryRow>> readRows)
        {
            this.openTarget = openTarget;
            this.readRows = readRows;
            var header = new StackPanel { Margin = new Thickness(0,0,0,16) };
            var heading = new DockPanel();
            refresh = Surface.Button(L.T("刷新", "Refresh"), RefreshNow);
            refresh.VerticalAlignment = VerticalAlignment.Center;
            Surface.Accessible(refresh, L.T("刷新设备总览", "Refresh devices"));
            SetDock(refresh, Dock.Right); heading.Children.Add(refresh);
            heading.Children.Add(Surface.Text(L.T("设备总览", "Devices"),24,Surface.Ink,FontWeights.SemiBold));
            header.Children.Add(heading);
            var intro = Surface.Label("",14);
            refreshFeedback = new RefreshFeedback(refresh,intro,L.T("读取所有播放、录音设备，以及各台设备上的应用音量", "Reload all playback and recording devices and their app volumes"));
            intro.Margin = new Thickness(0,5,8,0); intro.TextWrapping = TextWrapping.Wrap;
            header.Children.Add(intro);
            SetDock(header, Dock.Top); Children.Add(header);

            var card = new DockPanel { Margin = new Thickness(16) };
            var toolbar = new DockPanel { Margin = new Thickness(0,0,0,12) };
            toggleGroups = Surface.Button(L.T("全部收起", "Collapse all"),ToggleGroups);
            toggleGroups.IsEnabled = false;
            AutomationProperties.SetAutomationId(toggleGroups,"InventoryGroupToggleAll");
            toggleGroups.VerticalAlignment = VerticalAlignment.Top;
            SetDock(toggleGroups,Dock.Right); toolbar.Children.Add(toggleGroups);
            var actions = new WrapPanel();
            saveProfile = Surface.Button(L.T("保存方案…", "Save profile…"), SaveProfile);
            loadProfile = Surface.Button(L.T("载入方案…", "Load profile…"), LoadProfile);
            saveProfile.ToolTip = L.T("把当前能读取到的设备和应用音量保存到文件", "Save the available device and app volumes to a file");
            loadProfile.ToolTip = L.T("打开声音方案，预览哪些音量可以恢复", "Open a volume profile to preview what can be restored");
            saveProfile.Margin = new Thickness(0,0,8,0); actions.Children.Add(saveProfile); actions.Children.Add(loadProfile);
            toolbar.Children.Add(actions); SetDock(toolbar,Dock.Top); card.Children.Add(toolbar);
            profileFeedback.Visibility = Visibility.Collapsed; profileFeedback.TextWrapping = TextWrapping.Wrap;
            profileFeedback.Margin = new Thickness(0,0,0,12); SetDock(profileFeedback,Dock.Top); card.Children.Add(profileFeedback);
            var filters = new WrapPanel { Margin = new Thickness(0,0,0,9) };
            direction.ItemsSource = new[] { L.T("全部用途", "All modes"), L.T("播放", "Playback"), L.T("录音", "Recording") };
            kind.ItemsSource = new[] { L.T("全部类型", "All types"), L.T("设备", "Device"), L.T("应用", "App") };
            direction.SelectedIndex = kind.SelectedIndex = 0;
            direction.MinWidth = kind.MinWidth = 108;
            direction.SelectionChanged += delegate { ShowRows(); };
            kind.SelectionChanged += delegate { ShowRows(); };
            filters.Children.Add(FilterControl(L.T("用途", "Mode"), direction));
            filters.Children.Add(FilterControl(L.T("类型", "Type"), kind));
            search.Width = 171; search.ToolTip = L.T("搜索设备、应用、窗口标题或进程编号（PID）", "Search by device, app, window title, or process ID");
            search.TextChanged += delegate { ShowRows(); };
            filters.Children.Add(FilterControl(L.T("搜索", "Search"), search));
            SetDock(filters, Dock.Top); card.Children.Add(filters);
            count.Margin = new Thickness(0,10,0,0);
            count.Visibility = updated.Visibility = Visibility.Collapsed;
            count.HorizontalAlignment = HorizontalAlignment.Left;
            updated.Margin = new Thickness(12,10,0,0);
            AutomationProperties.SetAutomationId(count,"InventoryDeviceCount");
            AutomationProperties.SetAutomationId(updated,"InventoryUpdatedAt");
            ConfigureGrid();
            var results = new Grid();
            results.Children.Add(table);
            notice.TextWrapping = TextWrapping.Wrap; notice.TextAlignment = TextAlignment.Center;
            notice.Margin = new Thickness(20,32,20,0); notice.IsHitTestVisible = false;
            results.Children.Add(notice); card.Children.Add(new BackTop(results, table, count, updated));
            Children.Add(Surface.Card(card));
        }

        static string ProfileFilter { get { return L.T("SoundDesk 声音方案 (*.sounddesk.xml)|*.sounddesk.xml|XML 文件 (*.xml)|*.xml", "SoundDesk volume profiles (*.sounddesk.xml)|*.sounddesk.xml|XML files (*.xml)|*.xml"); } }

        void SetProfileFeedback(string message, bool problem)
        {
            profileFeedback.Text = message;
            profileFeedback.Foreground = Surface.Brush(problem ? "#954500" : Surface.Muted);
            profileFeedback.Visibility = Visibility.Visible;
        }
        async void SaveProfile()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter=ProfileFilter, DefaultExt=".sounddesk.xml", AddExtension=true,
                FileName=L.T("声音方案-", "Volume-profile-") + DateTime.Now.ToString("yyyyMMdd-HHmm"), Title=L.T("保存声音方案", "Save volume profile") };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            saveProfile.IsEnabled = loadProfile.IsEnabled = false;
            try
            {
                var snapshot = await Task.Run(() => { var s=VolumeProfiles.Capture(); VolumeProfiles.Save(dialog.FileName,s.Items); return s; });
                SetProfileFeedback(L.F("已保存 {0} 项至 {1}。", snapshot.Items.Count == 1 ? "Saved {0} item to {1}." : "Saved {0} items to {1}.", snapshot.Items.Count, System.IO.Path.GetFileName(dialog.FileName)) +
                    (snapshot.Warnings.Count>0 ? "\n"+String.Join("\n",snapshot.Warnings) : ""),snapshot.Warnings.Count>0);
            }
            catch (Exception error) { SetProfileFeedback(L.T("保存方案失败。", "Couldn't save the profile. ") + error.Message,true); }
            finally { saveProfile.IsEnabled = loadProfile.IsEnabled = true; }
        }

        async void LoadProfile()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter=ProfileFilter, DefaultExt=".sounddesk.xml", Title=L.T("选择要载入的声音方案", "Open volume profile") };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            saveProfile.IsEnabled = loadProfile.IsEnabled = false;
            try
            {
                var saved = await Task.Run(() => VolumeProfiles.Load(dialog.FileName));
                var current = await Task.Run(() => VolumeProfiles.Capture());
                var preview = new VolumeProfileDialog(VolumeProfiles.Match(saved,current.Items),current.Warnings,System.IO.Path.GetFileName(dialog.FileName));
                preview.Owner = Window.GetWindow(this);
                preview.ShowDialog();
                if (preview.Outcome != null) { SetProfileFeedback(preview.Outcome,false); Reload(); }
            }
            catch (Exception error) { SetProfileFeedback(L.T("载入方案失败。", "Couldn't load the profile. ") + error.Message,true); }
            finally { saveProfile.IsEnabled = loadProfile.IsEnabled = true; }
        }

        static FrameworkElement FilterControl(string label, Control control)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,0,14,6) };
            var text = Surface.Label(label); text.Margin = new Thickness(0,0,7,0);
            Surface.Accessible(control, L.F("总览{0}", "Devices: {0}", label));
            panel.Children.Add(text); panel.Children.Add(control);
            return panel;
        }

        void ConfigureGrid()
        {
            table.AutoGenerateColumns = false; table.IsReadOnly = true; table.CanUserAddRows = false;
            table.CanUserDeleteRows = false; table.CanUserResizeRows = false; table.CanUserSortColumns = false;
            table.SelectionMode = DataGridSelectionMode.Single;
            table.SelectionUnit = DataGridSelectionUnit.FullRow;
            table.IsSynchronizedWithCurrentItem = false;
            TableSurface.Configure(table, true);
            VirtualizingPanel.SetIsVirtualizingWhenGrouping(table, true);
            Surface.Accessible(table, L.T("设备总览列表", "Device list"));

            var expander = new FrameworkElementFactory(typeof(DeviceGroupExpander), "PART_Expander");
            expander.SetResourceReference(Control.TemplateProperty, "DeviceGroupExpanderTemplate");
            expander.SetBinding(Expander.IsExpandedProperty, new Binding("Name.IsExpanded") { Mode=BindingMode.TwoWay });
            expander.SetBinding(HeaderedContentControl.HeaderProperty, new Binding("Items[0].GroupLabel"));
            expander.SetBinding(AutomationProperties.NameProperty, new Binding("Items[0].GroupLabel"));
            expander.SetBinding(AutomationProperties.AutomationIdProperty, new Binding("Name.DeviceId"));
            expander.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter), "ItemsPresenter"));
            var groupStyle = new GroupStyle { ContainerStyle = new Style(typeof(GroupItem)) };
            groupStyle.ContainerStyle.Setters.Add(new Setter(Control.TemplateProperty,
                new ControlTemplate(typeof(GroupItem)) { VisualTree = expander }));
            table.GroupStyle.Add(groupStyle);

            var nameColumn = TableSurface.Column(L.T("名称", "Name"), "ObjectName", 185, 185, "Detail");
            table.Columns.Add(nameColumn);
            double typeWidth = L.English ? 76 : 60;
            table.Columns.Add(TableSurface.Column(L.T("类型", "Type"), "Kind", typeWidth, typeWidth));
            table.Columns.Add(TableSurface.Column(L.T("状态", "Status"), "Status", L.English ? 97 : 74, L.English ? 97 : 74, tooltip: "StatusDetail"));
            table.Columns.Add(TableSurface.Column(L.T("主音量", "Volume"), "Volume", 84, 84));
            var channelColumn = TableSurface.Column(L.T("声道", "Channels"), "Channels", 154, 154);
            table.Columns.Add(channelColumn);
            var button = new FrameworkElementFactory(typeof(Button));
            button.SetValue(ContentControl.ContentProperty, L.T("去调节", "Adjust"));
            button.SetValue(Control.ForegroundProperty, Surface.Brush(Surface.Accent));
            button.SetValue(Control.BackgroundProperty, Brushes.Transparent);
            button.SetValue(Control.BorderThicknessProperty, new Thickness(0)); button.SetValue(Control.PaddingProperty,new Thickness(6,0,6,0));
            button.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Left); button.SetValue(VerticalAlignmentProperty, VerticalAlignment.Top);
            button.SetValue(FrameworkElement.MinHeightProperty, 30.0); button.SetValue(MarginProperty, new Thickness(6,8,0,0));
            button.SetValue(ToolTipProperty, L.T("在「音量调节」中打开这台设备或这个应用", "Open this device or app in Volume mixer"));
            button.AddHandler(Button.ClickEvent,new RoutedEventHandler(delegate(object sender,RoutedEventArgs e) {
                var row = ((Button)sender).DataContext as InventoryRow;
                if (row != null) OpenRow(row);
                e.Handled = true;
            }));
            table.Columns.Add(new DataGridTemplateColumn { Header = L.T("操作", "Action"), Width = 64, CellTemplate = new DataTemplate { VisualTree = button } });
            double nameShare = .65;
            table.SizeChanged += delegate(object sender, SizeChangedEventArgs e) {
                if (!e.WidthChanged) return;
                // WPF groups can retain their widest scroll extent when the viewport narrows.
                // Allocate the two flexible columns from the viewport and retain user resizing.
                double nameExtra = Math.Max(0,nameColumn.ActualWidth-nameColumn.MinWidth);
                double channelExtra = Math.Max(0,channelColumn.ActualWidth-channelColumn.MinWidth);
                if (nameExtra+channelExtra > 1) nameShare = nameExtra/(nameExtra+channelExtra);
                double available = e.NewSize.Width - (double)table.FindResource(SystemParameters.VerticalScrollBarWidthKey)
                    - table.Columns.Where(c => c != nameColumn && c != channelColumn)
                        .Sum(c => c.Width.IsAbsolute ? c.Width.Value : c.ActualWidth);
                double remaining = Math.Max(0,available-nameColumn.MinWidth-channelColumn.MinWidth);
                double forName = Math.Round(remaining*nameShare);
                nameColumn.Width = nameColumn.MinWidth+forName;
                channelColumn.Width = channelColumn.MinWidth+remaining-forName;
            };
            table.MouseDoubleClick += delegate(object sender, MouseButtonEventArgs args)
            {
                var row = ItemsControl.ContainerFromElement(table, args.OriginalSource as DependencyObject) as DataGridRow;
                if (row != null && row.Item is InventoryRow) { OpenRow((InventoryRow)row.Item); args.Handled = true; }
            };
            table.PreviewKeyDown += delegate(object sender, KeyEventArgs args) {
                if (args.Key != Key.Enter || Keyboard.FocusedElement is ButtonBase) return;
                var focusedRow = ItemsControl.ContainerFromElement(table,args.OriginalSource as DependencyObject) as DataGridRow;
                if (focusedRow == null || !focusedRow.IsVisible || !(focusedRow.Item is InventoryRow)) return;
                OpenRow((InventoryRow)focusedRow.Item);
                args.Handled = true;
            };
        }

        void OpenRow(InventoryRow row) { openTarget(row.Device.Id,row.SessionId); }

        public void RefreshNow()
        {
            if (!refreshFeedback.Begin()) return;
            if (loading) refreshAgain = true;
            else Reload();
        }
        public async void Reload()
        {
            if (loading) return;
            long manual = refreshFeedback.ActiveRead;
            loading = true; failure = null;
            if (rows.Count == 0) ShowRows();
            try { rows = await Task.Run(readRows); lastRead = DateTime.Now; }
            catch (Exception error) { rows.Clear(); lastRead = null; failure = error.Message; }
            finally
            {
                if (SyncStatusChanged != null) {
                    string error = failure != null ? L.T("读取失败", "Couldn't read audio data") : null;
                    if (failure == null && rows.Any(row => !String.IsNullOrEmpty(row.Error) || row.UnavailableSessions > 0))
                        error = L.T("部分设备或应用音量暂时无法读取", "Some device or app volumes are temporarily unavailable");
                    SyncStatusChanged(lastRead,error);
                }
                loading = false; ShowRows(true);
                if (manual != 0)
                {
                    int unavailable = rows.Count(row => !String.IsNullOrEmpty(row.Error));
                    string message = failure == null ? L.F("已刷新 {0} 台设备、{1} 项应用音量", "Refreshed devices: {0}. App volumes: {1}",
                        rows.Count(row => !row.IsSession), rows.Count(row => row.IsSession)) : L.T("刷新失败，无法读取设备和应用", "Refresh failed. Couldn't read devices and apps.");
                    if (unavailable != 0) message += L.F("，{0} 项暂时无法读取", ". Temporarily unavailable: {0}", unavailable);
                    refreshFeedback.Finish(manual,message,failure == null && unavailable == 0);
                }
                bool again = refreshAgain; refreshAgain = false;
                if (again && IsVisible) Reload();
            }
        }

        public void NotifyChange()
        {
            if (!IsVisible) return;
            if (loading) refreshAgain = true;
            else Reload();
        }

        void ShowRows(bool preservePosition = false)
        {
            var previous = table.SelectedItem as InventoryRow;
            var focused = Keyboard.FocusedElement as ToggleButton;
            var focusedGroup = focused == null ? null : focused.TemplatedParent as DeviceGroupExpander;
            string focusedId = focusedGroup == null ? null : AutomationProperties.GetAutomationId(focusedGroup);
            var scroll = preservePosition && table.Template != null ?
                table.Template.FindName("DG_ScrollViewer",table) as ScrollViewer : null;
            double vertical = scroll == null ? 0 : scroll.VerticalOffset, horizontal = scroll == null ? 0 : scroll.HorizontalOffset;
            string query = search.Text.Trim();
            if (!String.Equals(query,searchTerm,StringComparison.OrdinalIgnoreCase))
            {
                searchTerm = query;
                searchGroups.Clear();
            }
            var visible = rows.Where(r =>
                (direction.SelectedIndex <= 0 || r.Device.IsCapture == (direction.SelectedIndex == 2)) &&
                (kind.SelectedIndex <= 0 || r.IsSession == (kind.SelectedIndex == 2)) &&
                LiveModel.Matches(query,r.ObjectName,r.Detail,r.Device.DisplayName,r.GroupLabel,r.WindowTitle,r.ProcessName,r.Device.Id)).ToList();
            var states = query.Length == 0 ? deviceGroups : searchGroups;
            shownGroups = new List<DeviceGroup>();
            foreach (var id in visible.Select(r=>r.Device.Id).Distinct())
            {
                DeviceGroup group;
                if (!states.TryGetValue(id,out group))
                    states[id] = group = new DeviceGroup(id,UpdateGroupAction);
                shownGroups.Add(group);
            }
            var view = new ListCollectionView(visible);
            view.GroupDescriptions.Add(new EndpointGrouping(states));
            table.ItemsSource = view;
            if (previous != null)
                table.SelectedItem = visible.FirstOrDefault(r => r.Device.Id == previous.Device.Id && r.SessionId == previous.SessionId);
            if (scroll != null && (vertical > 0 || horizontal > 0))
            {
                table.UpdateLayout();
                scroll.ScrollToVerticalOffset(vertical); scroll.ScrollToHorizontalOffset(horizontal);
            }
            if (focusedId != null)
            {
                table.UpdateLayout();
                RestoreGroupFocus(table,focusedId);
            }
            UpdateGroupAction();
            count.Text = L.F("{0} 台设备", shownGroups.Count == 1 ? "{0} device" : "{0} devices", shownGroups.Count);
            updated.Text = lastRead.HasValue ? L.F("更新于 {0}", "Updated at {0}", lastRead.Value.ToString("HH:mm:ss")) : "";
            count.Visibility = updated.Visibility = lastRead.HasValue ? Visibility.Visible : Visibility.Collapsed;
            notice.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            notice.Text = loading ? L.T("正在查找设备和应用…", "Looking for devices and apps…") : failure != null ? L.T("读取失败，可按 F5 重试。", "Couldn't read the data. Press F5 to try again. ") + failure :
                rows.Count == 0 ? L.T("Windows 当前没有可用的播放或录音设备。", "Windows has no available playback or recording devices.") : L.T("没有匹配的设备或应用，试试其他筛选条件。", "No matching devices or apps. Try changing the filters.");
        }

        void ToggleGroups()
        {
            bool expand = !shownGroups.Any(group=>group.IsExpanded);
            changingAll = true;
            try { foreach (var group in shownGroups) group.IsExpanded=expand; }
            finally { changingAll = false; UpdateGroupAction(); }
        }

        void UpdateGroupAction()
        {
            if (changingAll) return;
            bool collapse = shownGroups.Any(group=>group.IsExpanded);
            string action = collapse ? L.T("全部收起", "Collapse all") : L.T("全部展开", "Expand all");
            toggleGroups.IsEnabled = shownGroups.Count > 0;
            toggleGroups.Content = action;
            Surface.Accessible(toggleGroups,action);
            toggleGroups.ToolTip = collapse ? L.T("收起当前列表中的设备组", "Collapse the visible device groups") : L.T("展开当前列表中的设备组", "Expand the visible device groups");
        }

        static bool RestoreGroupFocus(DependencyObject parent,string deviceId)
        {
            for (int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {
                var child=VisualTreeHelper.GetChild(parent,i);
                var group=child as DeviceGroupExpander;
                if (group!=null && AutomationProperties.GetAutomationId(group)==deviceId)
                    return group.FocusHeader();
                if (group==null && RestoreGroupFocus(child,deviceId)) return true;
            }
            return false;
        }

        sealed class DeviceGroup : INotifyPropertyChanged
        {
            readonly Action changed;
            public string DeviceId { get; private set; }
            bool expanded = true;
            public DeviceGroup(string deviceId,Action changed) { DeviceId=deviceId; this.changed=changed; }
            public bool IsExpanded
            {
                get { return expanded; }
                set
                {
                    if (expanded==value) return;
                    expanded=value;
                    if (PropertyChanged!=null) PropertyChanged(this,new PropertyChangedEventArgs("IsExpanded"));
                    changed();
                }
            }
            public event PropertyChangedEventHandler PropertyChanged;
        }

        sealed class EndpointGrouping : GroupDescription
        {
            readonly Dictionary<string,DeviceGroup> states;
            public EndpointGrouping(Dictionary<string,DeviceGroup> states) { this.states=states; }
            public override object GroupNameFromItem(object item,int level,CultureInfo culture)
            {
                return states[((InventoryRow)item).Device.Id];
            }
        }
    }

    internal sealed class DeviceGroupExpander : Expander
    {
        ToggleButton header;
        RotateTransform arrow;

        public DeviceGroupExpander() { Focusable=false; }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            header = GetTemplateChild("HeaderSite") as ToggleButton;
            if (header == null) return;
            header.ApplyTemplate();
            var icon=header.Template.FindName("Chevron",header) as FrameworkElement;
            if (icon==null) return;
            arrow=new RotateTransform(IsExpanded ? 90 : 0);
            icon.RenderTransform=arrow;
        }

        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnPropertyChanged(e);
            if (arrow!=null && e.Property==IsExpandedProperty)
                Surface.Rotate(arrow,IsExpanded ? 90 : 0,IsLoaded && Surface.AllowsMotion(this));
        }

        internal bool FocusHeader() { return header!=null && header.Focus(); }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (header!=null && header.IsKeyboardFocusWithin &&
                (e.Key==Key.Enter || e.Key==Key.Left || e.Key==Key.Right))
            {
                bool expand=e.Key==Key.Enter ? !IsExpanded : e.Key==Key.Right;
                SetCurrentValue(IsExpandedProperty,expand);
                e.Handled=true;
                return;
            }
            base.OnPreviewKeyDown(e);
        }
    }
}
