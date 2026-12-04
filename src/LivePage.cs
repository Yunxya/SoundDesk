using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SoundDesk
{
    internal sealed class LivePage : DockPanel
    {
        readonly ComboBox devices = Surface.SelectBox();
        readonly StackPanel sessionHeader = new StackPanel();
        internal FrameworkElement DeviceGuideTarget { get { return devices; } }
        internal FrameworkElement SessionGuideTarget { get { return sessionHeader; } }
        readonly TextBlock count = Surface.Label("");
        readonly Button masterMute, refresh;
        readonly RefreshFeedback refreshFeedback;
        readonly Grid masterHost = new Grid();
        readonly Button channelToggle;
        readonly StackPanel deviceChannels = new StackPanel();
        readonly TextBlock channelCaption = Surface.Text("",14,Surface.Muted,FontWeights.Normal);
        readonly DisclosureMotion channelMotion;
        readonly List<VolumeLine> channelControls = new List<VolumeLine>();
        readonly TextBox search = new TextBox();
        readonly StackPanel rows = new StackPanel();
        readonly TextBlock empty = Surface.Label("");
        readonly TextBlock readIssue = Surface.Label(""), writeIssue = Surface.Label("");
        readonly DispatcherTimer clock;
        readonly Action<DateTime?,string> showSync;
        readonly Action<string> findSaved;
        readonly Dictionary<string, SessionRow> sessionRows = new Dictionary<string, SessionRow>();
        Task tail = Task.FromResult(0);
        VolumeLine master;
        string requestedDevice, loadedDevice, requestedSession;
        bool selecting, reading, redo, masterMuted;
        int generation, writing;
        List<SessionInfo> sessions = new List<SessionInfo>();
        Dictionary<int,string[]> windows = new Dictionary<int,string[]>();

        internal LivePage(Action<DateTime?,string> showSync, Action<string> findSaved)
        {
            this.showSync = showSync;
            this.findSaved = findSaved;
            var top = new DockPanel { Margin = new Thickness(0,0,0,16) };
            var readStatus = Surface.Label("");
            readStatus.Margin = new Thickness(0,5,0,0);
            readStatus.TextWrapping = TextWrapping.Wrap;
            SetDock(readStatus,Dock.Bottom); top.Children.Add(readStatus);
            refresh = Surface.Button(L.T("刷新", "Refresh"), RefreshNow);
            refreshFeedback = new RefreshFeedback(refresh,readStatus,L.T("读取设备列表、当前设备和各个应用的音量", "Reload the device list and current device and app volumes"));
            Surface.Accessible(refresh, L.T("刷新音量调节", "Refresh volume mixer"));
            refresh.VerticalAlignment = VerticalAlignment.Center;
            SetDock(refresh,Dock.Right); top.Children.Add(refresh);
            top.Children.Add(Surface.Text(L.T("音量调节", "Volume mixer"), 24, Surface.Ink, FontWeights.SemiBold));
            DockPanel.SetDock(top, Dock.Top);
            Children.Add(top);

            var body = new StackPanel();
            var deviceCard = new StackPanel { Margin = new Thickness(20,16,20,16) };
            deviceCard.Children.Add(Surface.Text(L.T("音频设备", "Audio device"), 16, Surface.Ink, FontWeights.SemiBold));
            var controller = Surface.Columns(Surface.Px(52), Surface.Star(1.05), Surface.Px(39), Surface.Star(), Surface.Px(49));
            controller.Margin = new Thickness(0,16,0,0);
            var tile = Surface.Tile("device", 43, 26, Surface.Header, Surface.Muted);
            tile.HorizontalAlignment = HorizontalAlignment.Left;
            Surface.Put(controller, tile, 0);
            var deviceArea = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            deviceArea.Children.Add(Surface.Label(L.T("当前设备", "Selected device"), 12));
            devices.Margin = new Thickness(0,4,0,0);
            devices.DisplayMemberPath = "DisplayName"; devices.SelectedValuePath = "Id";
            devices.ToolTip = L.T("选择要调节的播放或录音设备", "Choose a playback or recording device");
            Surface.Accessible(devices, L.T("当前音频设备", "Selected audio device"));
            devices.SelectionChanged += delegate
            {
                if (selecting || devices.SelectedValue == null) return;
                requestedSession = null;
                requestedDevice = (string)devices.SelectedValue;
                Notice(writeIssue, null);
                generation++;
                ClearControls(L.T("正在读取应用音量…", "Reading app volumes…"));
                Reload();
            };
            deviceArea.Children.Add(devices);
            Surface.Put(controller, deviceArea, 1);
            Surface.Put(controller, new Border { Width=1, Background=Surface.Brush(Surface.Divider), Margin=new Thickness(0,1,0,1) }, 2);
            var masterColumn = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            masterColumn.Children.Add(Surface.Label(L.T("设备主音量", "Device volume"), 12));
            masterColumn.Children.Add(masterHost);
            Surface.Put(controller, masterColumn, 3);
            masterMute = Surface.Button("", delegate
            {
                if (loadedDevice == null) return;
                var target = loadedDevice;
                bool desired = !masterMuted;
                ShowMasterMute(desired);
                Write(target, L.T("设备静音", "Mute device"), () => AudioEngine.SetMasterMute(target, desired));
            });
            masterMute.Width = 32; masterMute.Padding = new Thickness(4);
            masterMute.HorizontalAlignment = HorizontalAlignment.Right;
            masterMute.VerticalAlignment = VerticalAlignment.Bottom;
            Surface.Put(controller, masterMute, 4);
            deviceCard.Children.Add(controller);
            var channelHost = new Border { Child = deviceChannels };
            var channelTurn = new RotateTransform();
            channelMotion = new DisclosureMotion(channelHost,channelTurn);
            channelToggle = Surface.Button("", ToggleChannels);
            var channelLabel = new StackPanel { Orientation = Orientation.Horizontal };
            var channelArrow = Surface.Icon("chevron",16,Surface.Muted);
            channelArrow.RenderTransform = channelTurn; channelArrow.RenderTransformOrigin = new Point(.5,.5);
            channelLabel.Children.Add(channelArrow);
            channelCaption.Margin = new Thickness(7,0,0,0); channelLabel.Children.Add(channelCaption);
            channelToggle.Content = channelLabel;
            channelToggle.HorizontalAlignment = HorizontalAlignment.Left;
            channelToggle.Padding = new Thickness(4,2,7,2); channelToggle.MinHeight = 26;
            channelToggle.BorderBrush = Brushes.Transparent; channelToggle.Margin = new Thickness(0,8,0,0);
            deviceCard.Children.Add(channelToggle);
            deviceCard.Children.Add(channelHost);
            body.Children.Add(Surface.Card(deviceCard));
            readIssue.TextWrapping = writeIssue.TextWrapping = TextWrapping.Wrap;
            foreach (var notice in new[]{ readIssue, writeIssue })
            {
                notice.Foreground = Surface.Brush("#954500");
                notice.Visibility = Visibility.Collapsed;
                notice.Margin = new Thickness(0,10,0,0);
                body.Children.Add(notice);
            }
            var list = new StackPanel();
            var toolbar = Surface.Columns(GridLength.Auto, Surface.Star(), Surface.Px(200));
            toolbar.Margin = new Thickness(20,14,20,14);
            Surface.Put(toolbar, Surface.Text(L.T("应用音量", "App volumes"), 16, Surface.Ink, FontWeights.SemiBold), 0);
            count.Margin = new Thickness(10,0,0,0);
            Surface.Put(toolbar, count, 1);
            search.ToolTip = L.T("输入应用名称、窗口标题或进程编号", "Enter an app name, window title, or process ID");
            Surface.Accessible(search, L.T("搜索应用或窗口", "Search apps or windows"));
            search.TextChanged += delegate { Filter(); };
            Surface.Put(toolbar, Surface.SearchBox(search,L.T("搜索应用或窗口", "Search apps or windows"),true), 2);
            sessionHeader.Children.Add(toolbar);
            var heads = SessionRow.TableGrid(); heads.Height = 34; heads.Margin = new Thickness(14,0,16,0);
            var appHead = Surface.Label(L.T("应用 / 窗口", "App / window"), 12); appHead.Margin = new Thickness(18,0,0,0);
            Surface.Put(heads, appHead, 0); Surface.Put(heads, Surface.Label(L.T("状态", "Status"),12), 1);
            Surface.Put(heads, Surface.Label(L.T("音量", "Volume"),12), 2);
            var muteHead = Surface.Label(L.T("静音", "Mute"),12); muteHead.HorizontalAlignment = HorizontalAlignment.Right;
            Surface.Put(heads, muteHead, 3);
            sessionHeader.Children.Add(new Border { Background = Surface.Brush(Surface.Header), Child = heads });
            list.Children.Add(sessionHeader);
            list.Children.Add(rows);
            empty.TextWrapping = TextWrapping.Wrap; empty.TextAlignment = TextAlignment.Center;
            empty.Margin = new Thickness(18,36,18,36); list.Children.Add(empty);
            var card = Surface.Card(list); card.Margin = new Thickness(0,16,0,0); body.Children.Add(card);
            Children.Add(new BackTop(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false }));
            ShowMasterMute(false);
            ClearControls(L.T("正在读取应用音量…", "Reading app volumes…"));
            clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            clock.Tick += delegate { if (IsVisible && writing == 0 && !reading) Reload(); };
            Loaded += delegate { clock.Start(); Reload(); };
            Unloaded += delegate { clock.Stop(); };
        }

        void ShowMasterMute(bool value)
        {
            masterMuted = value;
            masterMute.Content = Surface.Icon(value ? "mute" : "speaker", 17, value ? Surface.Ink : Surface.Muted);
            masterMute.Background = Surface.Brush(value ? Surface.Selected : Surface.Panel);
            masterMute.ToolTip = value ? L.T("取消设备静音", "Unmute device") : L.T("设备静音", "Mute device");
            Surface.Accessible(masterMute, (string)masterMute.ToolTip);
        }
        static void Notice(TextBlock text, string message)
        {
            text.Text = message ?? "";
            text.Visibility = String.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }
        void ClearControls(string message)
        {
            loadedDevice = null;
            masterMute.IsEnabled = false;
            masterHost.Children.Clear();
            channelControls.Clear(); deviceChannels.Children.Clear(); channelMotion.SetExpanded(false,false);
            channelToggle.Visibility = Visibility.Collapsed;
            rows.Children.Clear(); sessionRows.Clear(); sessions.Clear();
            count.Text = ""; empty.Text = message; empty.Visibility = Visibility.Visible;
        }
        public void RefreshNow()
        {
            if (!refreshFeedback.Begin()) return;
            Notice(writeIssue, null);
            Reload();
        }
        internal void RestoreSelection(LivePage previous)
        {
            requestedDevice = previous.requestedDevice;
            search.Text = previous.search.Text;
        }

        internal void SelectDevice(string id, string sessionId = null)
        {
            if (String.IsNullOrEmpty(id)) return;
            requestedSession = sessionId;
            if (sessionId != null) search.Clear();
            if (requestedDevice == id) { if (IsLoaded) Reload(); return; }
            generation++;
            requestedDevice = id;
            Notice(writeIssue, null);
            ClearControls(L.T("正在读取应用音量…", "Reading app volumes…"));
            if (IsLoaded) Reload();
        }
        internal void NotifyChange()
        {
            if (IsLoaded && IsVisible) Reload();
        }
        void RenderChannelToggle()
        {
            int count = channelControls.Count;
            if (count == 0 && channelMotion.Expanded) channelMotion.SetExpanded(false,false);
            channelToggle.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
            string caption = L.F("分声道调节（{0} 声道）", count == 1 ? "Channel controls ({0} channel)" : "Channel controls ({0} channels)", count);
            channelCaption.Text = caption;
            channelToggle.ToolTip = channelMotion.Expanded ? L.T("收起分声道调节", "Hide channel controls") : L.T("展开分声道调节", "Show channel controls");
            Surface.Accessible(channelToggle, caption);
        }
        void ToggleChannels()
        {
            channelMotion.SetExpanded(!channelMotion.Expanded,true);
            RenderChannelToggle();
        }
        void SyncDeviceChannels(string id, double[] values)
        {
            if (values == null) values = new double[0];
            if (values.Length != channelControls.Count)
            {
                deviceChannels.Children.Clear(); channelControls.Clear();
                for (int i = 0; i < values.Length; i++)
                {
                    int channel = i;
                    string name = LiveModel.ChannelName(i, values.Length);
                    var row = Surface.Columns(Surface.Px(L.English ? 98 : 74),Surface.Star());
                    row.Margin = new Thickness(8,4,0,0);
                    Surface.Put(row, Surface.Label(name),0);
                    string deviceChannel = L.F("设备{0}", "Device: {0}", name);
                    var control = new VolumeLine(deviceChannel, value => Write(id, deviceChannel,
                        () => AudioEngine.SetDeviceChannelVolume(id,channel,value)));
                    Surface.Put(row,control,1); channelControls.Add(control); deviceChannels.Children.Add(row);
                }
                RenderChannelToggle();
            }
            for (int i = 0; i < values.Length; i++) channelControls[i].Sync(values[i]);
        }
        async void Write(string target, string description, Action operation)
        {
            writing++; generation++;
            var task = tail.ContinueWith(ignored => operation(), TaskScheduler.Default);
            tail = task;
            try { await task; }
            catch (Exception ex)
            {
                if (target == requestedDevice)
                    Notice(writeIssue, L.F("{0}更改失败。请检查设备是否已连接、应用是否仍在运行，然后重试。{1}", "Couldn't change {0}. Check that the device is connected and the app is still running, then try again. {1}", description, ex.Message));
            }
            finally { writing--; if (writing == 0 && IsLoaded) Reload(); }
        }
        sealed class Snapshot
        {
            public List<DeviceInfo> Devices;
            public string Id, Error;
            public LiveState State;
            public Dictionary<int,string[]> Windows;
        }
        static Snapshot Capture(string preferred)
        {
            var snap = new Snapshot { Devices = DeviceInventory.GetDevices() };
            var defaultDevice = snap.Devices.FirstOrDefault(d => d.IsDefault && !d.IsCapture);
            snap.Id = LiveModel.SelectDevice(snap.Devices.Select(d => d.Id), preferred, defaultDevice == null ? null : defaultDevice.Id);
            if (snap.Id != null)
            {
                try
                {
                    snap.State = AudioEngine.Read(snap.Id);
                    snap.Windows = WindowCatalog.Read(snap.State.Sessions.Select(s => s.ProcessId));
                }
                catch (Exception ex) { snap.Error = ex.Message; }
            }
            return snap;
        }
        public async void Reload()
        {
            if (reading || writing > 0) { redo = true; return; }
            reading = true; redo = false;
            long manual = refreshFeedback.ActiveRead;
            int ticket = generation;
            string preferred = requestedDevice;
            var task = tail.ContinueWith(ignored => Capture(preferred), TaskScheduler.Default);
            tail = task;
            try
            {
                var snapshot = await task;
                if (ticket != generation || !IsLoaded) return;
                ApplySnapshot(snapshot);
                if (manual != 0)
                {
                    string message = L.F("已刷新 {0} 台音频设备", "Audio devices refreshed: {0}", snapshot.Devices.Count);
                    if (snapshot.Error != null) message += L.T("，当前设备读取失败", ". Couldn't read the selected device");
                    if (snapshot.State != null) message += L.F("，当前设备有 {0} 项应用音量", ". App volumes on this device: {0}", snapshot.State.Sessions.Count);
                    if (snapshot.State != null && snapshot.State.UnavailableSessionCount > 0)
                        message += L.F("，另有 {0} 项暂时无法读取", ". Temporarily unavailable: {0}", snapshot.State.UnavailableSessionCount);
                    refreshFeedback.Finish(manual,message,snapshot.Error == null);
                }
            }
            catch (Exception ex)
            {
                if (ticket == generation && IsLoaded)
                {
                    showSync(null,L.T("音频服务不可用", "Audio service unavailable")); ClearControls(L.T("无法读取应用音量", "Couldn't read app volumes"));
                    if (manual != 0) refreshFeedback.Finish(manual,L.T("刷新失败，无法读取音频设备", "Refresh failed. Couldn't read audio devices."), false);
                    Notice(readIssue, L.T("读取失败，可按 F5 重试。", "Couldn't read the data. Press F5 to try again. ") + ex.Message);
                    selecting = true;
                    try { devices.ItemsSource = null; }
                    finally { selecting = false; }
                }
            }
            finally
            {
                reading = false;
                if (redo && writing == 0 && IsLoaded) Reload();
            }
        }
        void ApplySnapshot(Snapshot snap)
        {
            requestedDevice = snap.Id;
            selecting = true;
            try
            {
                var previous = devices.ItemsSource as List<DeviceInfo>;
                bool changed = previous == null || !previous.Select(d => new { d.Id, d.DisplayName, d.IsDefault })
                    .SequenceEqual(snap.Devices.Select(d => new { d.Id, d.DisplayName, d.IsDefault }));
                if (changed) devices.ItemsSource = snap.Devices;
                devices.SelectedValue = snap.Id;
            }
            finally { selecting = false; }
            Notice(readIssue, snap.Error);
            if (snap.State == null)
            {
                ClearControls(snap.Error != null ? L.T("无法读取这台设备上的应用音量，请切换设备或刷新。", "Couldn't read app volumes on this device. Choose another device or refresh.") : L.T("未检测到音频设备", "No audio devices found"));
                showSync(null,snap.Error == null ? L.T("等待音频设备", "Waiting for an audio device") : L.T("读取失败", "Couldn't read audio data"));
                return;
            }
            if (loadedDevice != snap.Id)
            {
                Notice(writeIssue, null);
                ClearControls("");
                loadedDevice = snap.Id;
                var target = snap.Id;
                master = new VolumeLine(L.T("设备主音量", "Device volume"), value => Write(target, L.T("设备主音量", "Device volume"), () => AudioEngine.SetMasterVolume(target, value)));
                masterHost.Children.Add(master);
            }
            masterMute.IsEnabled = true; master.Sync(snap.State.MasterVolume); ShowMasterMute(snap.State.MasterMuted);
            SyncDeviceChannels(snap.Id, snap.State.DeviceChannels);
            sessions = snap.State.Sessions;
            windows = snap.Windows ?? new Dictionary<int,string[]>();
            var ids = new HashSet<string>(sessions.Select(s => s.Id));
            foreach (var old in sessionRows.Keys.Where(id => !ids.Contains(id)).ToList())
            {
                rows.Children.Remove(sessionRows[old]); sessionRows.Remove(old);
            }
            bool isCapture = snap.Devices.Any(d => d.Id == snap.Id && d.IsCapture);
            foreach (var session in sessions.OrderBy(s => s.IsSystemSounds).ThenBy(s => s.DisplayName).ThenBy(s => s.ProcessId))
            {
                SessionRow row;
                if (!sessionRows.TryGetValue(session.Id, out row))
                {
                    string targetDevice = snap.Id;
                    row = new SessionRow(targetDevice, session, (name, operation) => Write(targetDevice, name, operation), findSaved, isCapture);
                    sessionRows.Add(session.Id, row); rows.Children.Add(row);
                }
                else row.Sync(session);
                string[] titles;
                windows.TryGetValue(session.ProcessId, out titles);
                row.ShowWindows(titles);
            }
            Filter();
            if (requestedSession != null)
            {
                SessionRow targetRow;
                if (sessionRows.TryGetValue(requestedSession, out targetRow)) targetRow.Reveal();
                else Notice(readIssue, L.T("所选的音量项已关闭。下方列出这台设备上仍可调节的应用。", "The selected app volume is no longer available. You can still adjust the apps listed below."));
                requestedSession = null;
            }
            string problem=null;
            if (snap.State.UnavailableSessionCount > 0) {
                problem=L.F("{0} 项应用音量暂时无法读取", "App volumes temporarily unavailable: {0}", snap.State.UnavailableSessionCount);
                Notice(readIssue, L.F("另有 {0}。", "{0}.", problem));
            }
            showSync(DateTime.Now,problem);
        }
        void Filter()
        {
            if (loadedDevice == null) return;
            int visible = 0;
            foreach (var s in sessions)
            {
                string[] titles;
                bool match = LiveModel.Matches(search.Text, s.DisplayName, s.ProcessName, s.WindowTitle, s.ProcessId.ToString())
                    || (windows.TryGetValue(s.ProcessId, out titles) && LiveModel.Matches(search.Text, titles));
                sessionRows[s.Id].Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            }
            foreach (SessionRow row in rows.Children)
            {
                if (row.Visibility != Visibility.Visible) continue;
                row.SetAlternate((visible % 2) != 0);
                visible++;
            }
            count.Text = String.IsNullOrWhiteSpace(search.Text) ? L.F("{0} 项", sessions.Count == 1 ? "{0} item" : "{0} items", sessions.Count) : visible + " / " + sessions.Count;
            empty.Visibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
            empty.Text = sessions.Count == 0 ? L.T("这台设备上暂无应用音量可调", "No app volumes are available on this device") : L.T("没有找到匹配的应用或窗口", "No matching apps or windows");
        }
    }
}
