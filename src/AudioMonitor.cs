using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace SoundDesk
{
    // All registrations, baselines, comparisons and COM release run on one MTA
    // worker. The native callbacks only copy their ephemeral payloads and enqueue work.
    internal sealed class AudioMonitor : IDisposable
    {
        readonly Action<AudioChange> changed;
        readonly Action<string> status;
        readonly Action topology;
        readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
        readonly Dictionary<string, Endpoint> endpoints = new Dictionary<string, Endpoint>(StringComparer.OrdinalIgnoreCase);
        readonly object lifecycle = new object();
        Thread worker;
        bool stopping;
        IMMDeviceEnumerator enumerator;
        int discoveryQueued, failedDevices, unreadableFlows;
        string lastStatus;
        volatile Func<string> statusText;

        public AudioMonitor(Action<AudioChange> onChange, Action<string> onStatus, Action topologyChanged = null)
        {
            if (onChange == null || onStatus == null) throw new ArgumentNullException();
            changed = onChange; status = onStatus; topology = topologyChanged ?? delegate { };
        }

        public void Start()
        {
            lock (lifecycle)
            {
                if (stopping) throw new ObjectDisposedException("AudioMonitor");
                if (worker != null) return;
                worker = new Thread(Run) { IsBackground = true, Name = "SoundDesk Core Audio events" };
                worker.SetApartmentState(ApartmentState.MTA);
                worker.Start();
            }
        }

        internal void Post(Action action)
        {
            lock (lifecycle) { if (!stopping) queue.Add(action); }
        }

        public void Dispose()
        {
            Thread thread;
            lock (lifecycle)
            {
                if (stopping) return;
                stopping = true; thread = worker; queue.CompleteAdding();
                if (thread == null) queue.Dispose();
            }
            if (thread != null && thread != Thread.CurrentThread) thread.Join();
        }

        void Run()
        {
            int hr = CoInitializeEx(IntPtr.Zero, 0);
            try
            {
                Marshal.ThrowExceptionForHR(hr);
                using (var life = new NativeLifetime())
                {
                    // Recover after the audio service or an endpoint becomes available again.
                    var retry = Stopwatch.StartNew();
                    while (!queue.IsCompleted)
                    {
                        if (enumerator == null || retry.Elapsed.TotalSeconds >= 10)
                        {
                            retry.Restart();
                            try
                            {
                                if (enumerator == null)
                                {
                                    var next = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                                    try
                                    {
                                        life.Listen<IMonitorDevices>(new DeviceSink(QueueDiscovery),
                                            next.RegisterEndpointNotificationCallback, next.UnregisterEndpointNotificationCallback);
                                        enumerator = next;
                                    }
                                    catch { Marshal.ReleaseComObject(next); throw; }
                                }
                                Discover();
                            }
                            catch (Exception ex) { SetStatus(() => L.T("正在等待 Windows 音频服务 · ", "Waiting for Windows Audio · ") + ex.Message); }
                        }
                        Action action;
                        if (queue.TryTake(out action, enumerator == null ? 2000 : 1000))
                        {
                            try { action(); }
                            catch (Exception ex) { SetStatus(() => L.T("部分通知暂时不可用 · ", "Some notifications are unavailable · ") + ex.Message); }
                        }
                    }
                }
            }
            catch (Exception ex) { SetStatus(() => L.T("无法开始记录音量变化 · ", "Couldn’t start monitoring volume changes · ") + ex.Message); }
            finally
            {
                foreach (var endpoint in endpoints.Values) endpoint.Dispose();
                endpoints.Clear();
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
                lock (lifecycle) { stopping = true; queue.Dispose(); }
                if (hr >= 0) CoUninitialize();
            }
        }

        void QueueDiscovery()
        {
            if (Interlocked.Exchange(ref discoveryQueued, 1) != 0) return;
            Post(delegate
            {
                Interlocked.Exchange(ref discoveryQueued, 0);
                try { Discover(); }
                finally { topology(); }  // Default role and device properties can change with the same endpoint count.
            });
        }

        internal static IEnumerable<string> RemovedDevices(IEnumerable<DeviceInfo> known, ISet<string> active, ISet<bool> failedFlows)
        {
            return known.Where(d => !failedFlows.Contains(d.IsCapture) && !active.Contains(d.Id)).Select(d => d.Id);
        }

        void Discover()
        {
            var devices = new List<DeviceInfo>();
            var failedFlows = new HashSet<bool>();
            for (int flow = 0; flow <= 1; flow++)
            {
                try { devices.AddRange(AudioEngine.GetDevicesForFlow(flow)); }
                catch (COMException) { failedFlows.Add(flow == 1); }
                catch (UnauthorizedAccessException) { failedFlows.Add(flow == 1); }
            }
            var active = new HashSet<string>(devices.Select(d => d.Id), StringComparer.OrdinalIgnoreCase);
            bool topologyChanged = false;
            foreach (var id in RemovedDevices(endpoints.Values.Select(e => e.Device),active,failedFlows).ToList())
            {
                endpoints[id].Dispose(); endpoints.Remove(id); topologyChanged = true;
            }
            failedDevices = 0;
            foreach (var device in devices)
            {
                Endpoint endpoint;
                if (endpoints.TryGetValue(device.Id, out endpoint))
                {
                    if (endpoint.Device.Name != device.Name || endpoint.Device.IsDefault != device.IsDefault) topologyChanged = true;
                    endpoint.Device.Name = device.Name; endpoint.Device.IsUnnamed = device.IsUnnamed; endpoint.Device.IsDefault = device.IsDefault;
                    try { endpoint.Refresh(); continue; }
                    catch (COMException) { endpoint.Dispose(); endpoints.Remove(device.Id); topologyChanged = true; }
                }
                endpoint = new Endpoint(this, device);
                try { endpoint.Open(enumerator); endpoints.Add(device.Id, endpoint); topologyChanged = true; }
                catch (COMException) { endpoint.Dispose(); failedDevices++; }
                catch (UnauthorizedAccessException) { endpoint.Dispose(); failedDevices++; }
            }
            if (topologyChanged) topology();
            unreadableFlows = failedFlows.Count;
            ReportCoverage();
        }

        void ReportCoverage()
        {
            var watching = endpoints.Values.Where(e => e.VolumeAvailable || e.SessionsAvailable).ToList();
            int playback = watching.Count(e => !e.Device.IsCapture), recording = watching.Count - playback;
            int apps = endpoints.Values.Sum(e => e.Sessions.Count), failed = failedDevices;
            bool listsMissing = unreadableFlows > 0, volumesMissing = endpoints.Values.Any(e => !e.VolumeAvailable);
            bool appsMissing = endpoints.Values.Any(e => !e.SessionsAvailable || e.UnavailableSessions > 0);
            bool callsMissing = watching.Any(e => !e.Device.IsCapture && !e.DuckAvailable);
            SetStatus(delegate {
                string message = L.F("正在记录 {0} 台播放设备 · {1} 台录音设备 · {2} 项应用音量",
                    "Monitoring playback devices: {0} · Recording devices: {1} · App volumes: {2}", playback, recording, apps);
                if (failed > 0) message += L.F(" · {0} 台设备的音量变化暂时无法记录", " · Devices unavailable for monitoring: {0}", failed);
                if (listsMissing) message += L.T(" · 部分设备列表暂时无法读取", " · Some device lists are unavailable");
                if (volumesMissing) message += L.T(" · 部分设备的音量暂时无法读取", " · Some device volumes are unavailable");
                if (appsMissing) message += L.T(" · 部分应用的音量暂时无法读取", " · Some app volumes are unavailable");
                if (callsMissing) message += L.T(" · 部分播放设备不报告通话状态", " · Some playback devices do not report call activity");
                return message;
            });
        }

        void SetStatus(Func<string> message)
        {
            statusText = message;
            string value = message();
            if (lastStatus == value) return;
            lastStatus = value; status(value);
        }
        internal string CurrentStatus
        {
            get {
                var message = statusText;
                return message == null ? L.T("正在连接音频服务", "Connecting to the Windows audio service") : message();
            }
        }

        sealed class Endpoint : IDisposable
        {
            readonly AudioMonitor monitor;
            readonly NativeLifetime life = new NativeLifetime();
            readonly NativeLifetime volumeLife = new NativeLifetime();
            readonly NativeLifetime sessionLife = new NativeLifetime();
            readonly Subject deviceSubject;
            public readonly DeviceInfo Device;
            public readonly Dictionary<string, Session> Sessions = new Dictionary<string, Session>(StringComparer.Ordinal);
            IAudioSessionManager2 manager;
            IMMDevice device;
            bool disposed;
            internal bool DuckAvailable;
            internal bool VolumeAvailable;
            internal bool SessionsAvailable { get { return manager != null; } }
            internal int UnavailableSessions;

            public Endpoint(AudioMonitor monitor, DeviceInfo device)
            {
                this.monitor = monitor; Device = device;
                deviceSubject = new Subject(monitor.changed, device, null);
            }

            public void Open(IMMDeviceEnumerator enumerator)
            {
                IMMDevice raw; enumerator.GetDevice(Device.Id, out raw);
                device = life.Own(raw); Refresh();
            }

            public void Refresh()
            {
                if (!VolumeAvailable)
                {
                    try { RegisterVolume(); VolumeAvailable = true; }
                    catch (COMException ex) { volumeLife.Dispose(); if (Disconnected(ex.ErrorCode)) throw; }
                    catch (UnauthorizedAccessException) { volumeLife.Dispose(); }
                    catch (InvalidCastException) { volumeLife.Dispose(); }
                }
                bool registering = manager == null;
                try
                {
                    if (registering) RegisterSessions();
                    DiscoverSessions();
                }
                catch (COMException ex) { if (Disconnected(ex.ErrorCode)) throw; EnumerationUnavailable(registering); }
                catch (UnauthorizedAccessException) { EnumerationUnavailable(registering); }
                catch (InvalidCastException) { EnumerationUnavailable(registering); }
            }
            void EnumerationUnavailable(bool registrationIncomplete)
            {
                if (registrationIncomplete) ReleaseSessions();
                UnavailableSessions = Math.Max(1,UnavailableSessions);
            }

            static bool Disconnected(int hr)
            {
                return hr == unchecked((int)0x88890004) || hr == unchecked((int)0x88890010) ||
                       hr == unchecked((int)0x800706BA) || hr == unchecked((int)0x80010108);
            }

            void RegisterVolume()
            {
                var volume = volumeLife.Activate<IAudioEndpointVolume>(device);
                var volumeSink = new EndpointSink(delegate(DateTimeOffset time, Guid context, float level, bool mute, float[] levels)
                {
                    monitor.Post(delegate
                    {
                        if (disposed) return;
                        deviceSubject.EndpointVolume(time,context,level,mute,levels);
                    });
                });
                volumeLife.Listen<IMonitorEndpoint>(volumeSink, volume.RegisterControlChangeNotify, volume.UnregisterControlChangeNotify);
                try
                {
                    float scalar; bool muted;
                    volume.GetMasterVolumeLevelScalar(out scalar); volume.GetMute(out muted);
                    var channels = AudioEngine.ReadEndpointChannels(volume);
                    monitor.Post(delegate { if (!disposed) deviceSubject.Seed(scalar * 100.0, muted, channels); });
                }
                catch (COMException ex) { if (Disconnected(ex.ErrorCode)) throw; } // Keep a successful subscription without a baseline.
                catch (UnauthorizedAccessException) { }
            }

            void RegisterSessions()
            {
                manager = sessionLife.Activate<IAudioSessionManager2>(device);
                var subscribedManager = manager;
                var created = new NewSessionSink(s => monitor.Post(delegate
                {
                    if (!ReferenceEquals(manager, subscribedManager)) { Marshal.ReleaseComObject(s); return; }
                    Attach(s); monitor.ReportCoverage();
                }));
                sessionLife.Listen<IMonitorNewSession>(created, manager.RegisterSessionNotification, manager.UnregisterSessionNotification);
                if (Device.IsCapture) return;
                try
                {
                    var duck = new DuckSink(delegate(DateTimeOffset time, bool value, string communicationSession)
                    {
                        monitor.Post(delegate
                        {
                            if (!disposed && ReferenceEquals(manager,subscribedManager))
                                deviceSubject.Communication(time,communicationSession,value);
                        });
                    });
                    sessionLife.Listen<IMonitorDuck>(duck, p => manager.RegisterDuckNotification(null, p), manager.UnregisterDuckNotification);
                    DuckAvailable = true;
                }
                catch (COMException) { }
                catch (UnauthorizedAccessException) { }
                catch (NotImplementedException) { }
            }

            public void DiscoverSessions()
            {
                IAudioSessionEnumerator list;
                manager.GetSessionEnumerator(out list);
                try
                {
                    // Mandatory after RegisterSessionNotification; the manager starts
                    // delivering new-session callbacks after the first GetCount.
                    int count; list.GetCount(out count);
                    UnavailableSessions = 0;
                    for (int i = 0; i < count; i++)
                    {
                        try { object item; list.GetSession(i, out item); Attach(item); }
                        catch (COMException ex) { if (Disconnected(ex.ErrorCode)) throw; UnavailableSessions++; }
                        catch (UnauthorizedAccessException) { UnavailableSessions++; }
                        catch (InvalidCastException) { UnavailableSessions++; }
                    }
                }
                finally { Marshal.ReleaseComObject(list); }
            }

            void Attach(object item)
            {
                try
                {
                    if (disposed || item == null) return;
                    var control = (IAudioSessionControl2)item;
                    string id; control.GetSessionInstanceIdentifier(out id);
                    if (Sessions.ContainsKey(id)) return;
                    int state; control.GetState(out state);
                    if (state == 2) return;
                    var session = new Session(monitor, Device, id, delegate
                    {
                        Session ended;
                        if (Sessions.TryGetValue(id, out ended)) { ended.Dispose(); Sessions.Remove(id); monitor.topology(); monitor.ReportCoverage(); }
                    });
                    // Transfer exactly one RCW reference acquired by GetSession or the callback.
                    item = null;
                    try { session.Open(control); Sessions.Add(id, session); monitor.topology(); }
                    catch { session.Dispose(); throw; }
                }
                finally { if (item != null) Marshal.ReleaseComObject(item); }
            }

            public void Dispose()
            {
                disposed = true; ReleaseSessions(); volumeLife.Dispose(); life.Dispose();
            }

            void ReleaseSessions()
            {
                bool hadSessions = Sessions.Count > 0;
                foreach (var session in Sessions.Values) session.Dispose();
                Sessions.Clear(); sessionLife.Dispose(); manager = null; DuckAvailable = false; deviceSubject.ResetCommunication();
                if (hadSessions && !disposed) monitor.topology();
            }
        }

        sealed class Session : IDisposable
        {
            readonly NativeLifetime life = new NativeLifetime();
            readonly Subject subject;
            readonly AudioMonitor monitor;
            readonly Action ended;
            bool disposed;

            public Session(AudioMonitor monitor, DeviceInfo device, string id, Action ended)
            {
                this.monitor = monitor; this.ended = ended;
                subject = new Subject(monitor.changed, device, new SessionInfo { Id = id, Name = "未识别应用", IsUnknown = true });
            }

            public void Open(IAudioSessionControl2 control)
            {
                life.Own(control);
                var sink = new SessionSink(
                    (time, ctx, level, mute) => monitor.Post(delegate { if (!disposed) subject.Simple(time, ctx, level, mute); }),
                    (time, ctx, levels, index) => monitor.Post(delegate { if (!disposed) subject.Channels(time, ctx, levels, index); }),
                    () => monitor.Post(delegate { if (!disposed) ended(); }));
                life.Listen<IMonitorSessionEvents>(sink, control.RegisterAudioSessionNotification, control.UnregisterAudioSessionNotification);
                // The callback is already registered during all metadata and volume lookups.
                // Queue the snapshot behind notifications received during those lookups.
                try
                {
                    var info = AudioEngine.DescribeForMonitoring(control);
                    if (info == null) { monitor.Post(delegate { if (!disposed) ended(); }); return; }
                    subject.SetSession(info);
                    monitor.Post(delegate { if (!disposed) subject.Seed(info.Volume,info.Muted,info.Channels); });
                }
                catch (COMException) { } // Continue receiving identifiable instance notifications.
                catch (UnauthorizedAccessException) { }
                catch (InvalidCastException) { }
            }
            public void Dispose() { disposed = true; life.Dispose(); }
        }

        internal sealed class Subject
        {
            readonly Action<AudioChange> changed;
            readonly DeviceInfo device;
            SessionInfo session;
            bool simpleKnown;
            bool? communication;
            float master;
            bool mute;
            float[] channels;
            public Subject(Action<AudioChange> changed, DeviceInfo device, SessionInfo session)
            { this.changed = changed; this.device = device; this.session = session; }

            internal void SetSession(SessionInfo info) { session = info; }
            internal void Seed(double volume, bool muted, double[] levels)
            {
                // Each notification category wins independently over a snapshot taken after registration.
                if (!simpleKnown) { master = (float)(volume / 100); mute = muted; simpleKnown = true; }
                if (channels == null) channels = levels.Select(v => (float)(v / 100)).ToArray();
            }

            internal void EndpointVolume(DateTimeOffset time, Guid context, float level, bool muted, float[] levels)
            {
                if (!simpleKnown && channels == null)
                {
                    master = level; mute = muted; simpleKnown = true; channels = (float[])levels.Clone();
                    string values = Percent(level,"0.##") + " · " + Mute(muted);
                    if (levels.Length > 0) values += " · " + FormatChannels(levels);
                    changed(Reading(time,context,"设备音量通知","未知",values));
                    return;
                }
                if (!simpleKnown)
                {
                    Simple(time,context,level,muted);
                    Channels(time,context,levels);
                    return;
                }
                // An endpoint callback carries master, mute and the complete channel vector.
                // A session channel callback does not carry a master observation.
                bool sameLayout = channels != null && channels.Length == levels.Length;
                var primary = LevelChange(time,context,"设备主音量",master,level);
                bool followsMaster = primary != null && sameLayout && context != AudioEngine.EndpointChannelContext &&
                    (context == AudioEngine.EndpointMasterContext || ChannelsFollowMaster(level,levels));
                var deltas = ChannelChanges(time,context,levels,UInt32.MaxValue);
                master = level;
                bool singleChannel = deltas.Count == 1 && (context == AudioEngine.EndpointChannelContext || levels.Length > 1);
                if (primary != null && sameLayout && deltas.Count > 0 && (followsMaster || singleChannel))
                {
                    // A per-channel edit can also move the endpoint's derived master reading.
                    var summary = (followsMaster ? primary : deltas[0]).Copy();
                    deltas.Insert(0, primary);
                    summary.DetailChanges = deltas.ToArray();
                    changed(summary);
                }
                else
                {
                    if (primary != null) changed(primary);
                    EmitChannels(deltas,sameLayout && levels.Length == 2);
                }
                MuteChange(time,context,muted);
            }

            bool ChannelsFollowMaster(float level, float[] levels)
            {
                // Balanced channels can snap to a different hardware step than the master.
                // The same direction on every previously and currently equal channel suffices.
                bool balanced = levels.Length > 0 && Math.Sign(level - master) == Math.Sign(levels[0] - channels[0]);
                bool proportional = true;
                int moving = 0;
                for (int i = 0; i < levels.Length; i++)
                {
                    // A channel already at zero stays there under any proportional scaling.
                    if (channels[i] == 0 && levels[i] == 0) { balanced = false; continue; }
                    if (channels[i] == levels[i]) return false;
                    moving++;
                    if (channels[i] != channels[0] || levels[i] != levels[0]) balanced = false;
                    if (master == 0)
                    {
                        if (channels[i] != 0 || levels[i] != level) proportional = false;
                        continue;
                    }
                    double expected = channels[i] * ((double)level / master);
                    // Permit float arithmetic noise, never a displayed-percent rounding window.
                    if (Math.Abs(expected - levels[i]) > Math.Max(expected, levels[i]) * 2e-7) proportional = false;
                }
                return (moving >= 2 || levels.Length == 1) && (balanced || proportional);
            }

            internal void Simple(DateTimeOffset time, Guid context, float level, bool muted)
            {
                if (!simpleKnown)
                {
                    master = level; mute = muted; simpleKnown = true;
                    // This combined notification doesn't say which of the two properties changed.
                    changed(Reading(time,context,session == null ? "设备音量 / 静音" : "应用音量 / 静音","未知",Percent(level,"0.##") + " · " + Mute(muted)));
                    return;
                }
                var movement = LevelChange(time,context,session == null ? "设备主音量" : "应用音量",master,level);
                master = level;
                if (movement != null) changed(movement);
                MuteChange(time,context,muted);
            }
            void MuteChange(DateTimeOffset time, Guid context, bool muted)
            {
                if (mute == muted) return;
                bool before = mute; mute = muted;
                changed(Reading(time,context,"静音",Mute(before),Mute(muted)));
            }
            internal void Channels(DateTimeOffset time, Guid context, float[] levels, uint changedChannel = UInt32.MaxValue)
            {
                EmitChannels(ChannelChanges(time,context,levels,changedChannel),
                    levels.Length == 2 && changedChannel == UInt32.MaxValue);
            }
            List<AudioChange> ChannelChanges(DateTimeOffset time, Guid context, float[] levels, uint changedChannel)
            {
                var deltas = new List<AudioChange>();
                if (channels == null || levels.Length != channels.Length)
                {
                    string previous = channels == null ? "未知" : FormatChannels(channels);
                    channels = (float[])levels.Clone();
                    if (changedChannel < levels.Length && previous == "未知")
                        deltas.Add(Reading(time,context,ChannelName(levels.Length,(int)changedChannel),"未知",Percent(levels[changedChannel],"0.##")));
                    else deltas.Add(Reading(time,context,"声道音量",previous,FormatChannels(levels)));
                    return deltas;
                }
                for (int i = 0; i < levels.Length; i++)
                {
                    if (channels[i] == levels[i]) continue;
                    deltas.Add(LevelChange(time,context,ChannelName(levels.Length,i),channels[i],levels[i]));
                    channels[i] = levels[i];
                }
                return deltas;
            }
            void EmitChannels(List<AudioChange> deltas, bool stereo)
            {
                if (stereo && deltas.Count == 2 &&
                    (deltas[0].AfterLevel > deltas[0].BeforeLevel) == (deltas[1].AfterLevel > deltas[1].BeforeLevel))
                {
                    var left = deltas[0];
                    var right = deltas[1];
                    var pair = left.Copy();
                    pair.Field = "左右声道";
                    if (left.BeforeLevel != right.BeforeLevel)
                    {
                        pair.Before = StereoText(left.Before,left.BeforeLevel.Value,right.Before,right.BeforeLevel.Value);
                        pair.BeforeLevel = null;
                    }
                    if (left.AfterLevel != right.AfterLevel)
                    {
                        pair.After = StereoText(left.After,left.AfterLevel.Value,right.After,right.AfterLevel.Value);
                        pair.AfterLevel = null;
                    }
                    pair.DetailChanges = deltas.ToArray();
                    changed(pair);
                }
                else foreach (var delta in deltas) changed(delta);
            }
            static string StereoText(string left, double leftLevel, string right, double rightLevel)
            {
                if (left == right)
                {
                    left = leftLevel.ToString("G9",CultureInfo.InvariantCulture) + "%";
                    right = rightLevel.ToString("G9",CultureInfo.InvariantCulture) + "%";
                }
                return "左 " + left + " / 右 " + right;
            }
            static string ChannelName(int length,int index)
            { return length == 2 ? (index == 0 ? "左声道" : "右声道") : "声道 " + (index + 1); }
            static string FormatChannels(float[] levels)
            {
                if (levels.Length == 0) return "无可用声道";
                return String.Join(" / ",levels.Select((level,i) => ChannelName(levels.Length,i) + " " + Percent(level,"0.##")));
            }
            internal void ResetCommunication() { communication = null; }
            internal void Communication(DateTimeOffset time, string communicationSession, bool active)
            {
                if (communication == active) return;
                string before = communication.HasValue ? (communication.Value ? "活动" : "结束") : "未知";
                communication = active;
                changed(new AudioChange { Time = time, DeviceId = device.Id, DeviceName = device.Name, Labels = GeneratedLabels(),
                    SessionId = communicationSession ?? "", Application = "Windows 通信", Field = "通信活动（系统通知）",
                    Before = before, After = active ? "活动" : "结束", Source = "Windows 通信策略" });
            }
            AudioChange LevelChange(DateTimeOffset time, Guid context, string field, float previous, float level)
            {
                if (previous == level) return null;
                string before = Percent(previous,"0.##"), after = Percent(level,"0.##");
                if (before == after) { before = Percent(previous,"G9"); after = Percent(level,"G9"); }
                return Reading(time,context,field,before,after,previous * 100.0,level * 100.0);
            }
            AudioChange Reading(DateTimeOffset time, Guid context, string field, string before, string next,
                double? beforeLevel = null, double? afterLevel = null)
            {
                return new AudioChange { Time = time, DeviceId = device.Id, DeviceName = device.Name,
                    IsCapture = device.IsCapture, SessionId = session == null ? "" : session.Id, ProcessId = session == null ? 0 : session.ProcessId,
                    Application = session == null ? (device.IsCapture ? "输入设备" : "输出设备") : session.Name, Field = field,
                    Before = before, After = next, BeforeLevel = beforeLevel, AfterLevel = afterLevel, Context = context, Labels = GeneratedLabels(),
                    Source = AudioEngine.IsOwnContext(context) ? "SoundDesk" : "Windows 通知（来源未提供）" };
            }
            AudioChange.GeneratedLabel GeneratedLabels()
            {
                var labels = AudioChange.GeneratedLabel.Identified;
                if (device.IsUnnamed) labels |= AudioChange.GeneratedLabel.UnnamedDevice;
                if (session != null && session.IsUnknown) labels |= AudioChange.GeneratedLabel.UnknownApp;
                if (session != null && session.IsSystemSounds) labels |= AudioChange.GeneratedLabel.SystemSounds;
                return labels;
            }
            static string Percent(float level, string format) { return (level * 100.0).ToString(format, CultureInfo.InvariantCulture) + "%"; }
            static string Mute(bool value) { return value ? "静音" : "未静音"; }
        }

        sealed class NativeLifetime : IDisposable
        {
            readonly Stack<Action> cleanup = new Stack<Action>();
            public T Own<T>(T value) where T : class
            { cleanup.Push(() => Marshal.ReleaseComObject(value)); return value; }
            public T Activate<T>(IMMDevice device) where T : class
            {
                var iid = typeof(T).GUID; object service;
                device.Activate(ref iid, 23, IntPtr.Zero, out service); return (T)Own(service);
            }
            public void Listen<T>(T sink, Action<IntPtr> register, Action<IntPtr> unregister)
            {
                var pointer = Marshal.GetComInterfaceForObject(sink, typeof(T));
                try { register(pointer); }
                catch { Marshal.Release(pointer); throw; }
                cleanup.Push(delegate
                {
                    try { unregister(pointer); }
                    finally { Marshal.Release(pointer); }
                });
            }
            public void Dispose()
            {
                while (cleanup.Count > 0)
                {
                    try { cleanup.Pop()(); }
                    catch (COMException) { /* The device or audio service may already have gone away. */ }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved, uint model);
        [DllImport("ole32.dll")] static extern void CoUninitialize();
    }

    [ComVisible(true), Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMonitorEndpoint { [PreserveSig] int OnNotify(IntPtr data); }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class EndpointSink : IMonitorEndpoint
    {
        readonly Action<DateTimeOffset,Guid,float,bool,float[]> deliver;
        internal EndpointSink(Action<DateTimeOffset,Guid,float,bool,float[]> deliver) { this.deliver = deliver; }
        public int OnNotify(IntPtr data)
        {
            if (data == IntPtr.Zero) return 0;
            var now = DateTimeOffset.Now;
            var context = (Guid)Marshal.PtrToStructure(data, typeof(Guid));
            var count = Marshal.ReadInt32(data, 24);
            if (count < 0 || count > 1024) return 0;
            // AUDIO_VOLUME_NOTIFICATION_DATA contains a trailing variable-length float array.
            var levels = new float[count]; Marshal.Copy(IntPtr.Add(data, 28), levels, 0, count);
            var master = (float)Marshal.PtrToStructure(IntPtr.Add(data, 20), typeof(float));
            deliver(now, context, master, Marshal.ReadInt32(data, 16) != 0, levels);
            return 0;
        }
    }

    [ComVisible(true), Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMonitorNewSession { [PreserveSig] int OnSessionCreated([MarshalAs(UnmanagedType.IUnknown)] object session); }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class NewSessionSink : IMonitorNewSession
    {
        readonly Action<object> deliver;
        internal NewSessionSink(Action<object> deliver) { this.deliver = deliver; }
        public int OnSessionCreated(object session) { deliver(session); return 0; }
    }

    [ComVisible(true), Guid("24918ACC-64B3-37C1-8CA9-74A66E9957A8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMonitorSessionEvents
    {
        [PreserveSig] int OnDisplayNameChanged(IntPtr name, IntPtr context);
        [PreserveSig] int OnIconPathChanged(IntPtr path, IntPtr context);
        [PreserveSig] int OnSimpleVolumeChanged(float volume, [MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        [PreserveSig] int OnChannelVolumeChanged(int count, IntPtr levels, uint channel, ref Guid context);
        [PreserveSig] int OnGroupingParamChanged(IntPtr grouping, IntPtr context);
        [PreserveSig] int OnStateChanged(int state);
        [PreserveSig] int OnSessionDisconnected(int reason);
    }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class SessionSink : IMonitorSessionEvents
    {
        readonly Action<DateTimeOffset,Guid,float,bool> simple;
        readonly Action<DateTimeOffset,Guid,float[],uint> channels;
        readonly Action ended;
        internal SessionSink(Action<DateTimeOffset,Guid,float,bool> simple, Action<DateTimeOffset,Guid,float[],uint> channels, Action ended)
        { this.simple = simple; this.channels = channels; this.ended = ended; }
        public int OnSimpleVolumeChanged(float level, bool muted, ref Guid context)
        { simple(DateTimeOffset.Now, context, level, muted); return 0; }
        public int OnChannelVolumeChanged(int count, IntPtr values, uint channel, ref Guid context)
        {
            if (values == IntPtr.Zero || count < 1 || count > 1024) return 0;
            var now = DateTimeOffset.Now;
            var levels = new float[count]; Marshal.Copy(values, levels, 0, count);
            channels(now, context, levels, channel); return 0;
        }
        public int OnStateChanged(int state) { if (state == 2) ended(); return 0; }
        public int OnSessionDisconnected(int reason) { ended(); return 0; }
        public int OnDisplayNameChanged(IntPtr name, IntPtr context) { return 0; }
        public int OnIconPathChanged(IntPtr path, IntPtr context) { return 0; }
        public int OnGroupingParamChanged(IntPtr grouping, IntPtr context) { return 0; }
    }

    [ComVisible(true), Guid("C3B284D4-6D39-4359-B3CF-B56DDB3BB39C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMonitorDuck
    {
        [PreserveSig] int OnVolumeDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, uint communications);
        [PreserveSig] int OnVolumeUnduckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId);
    }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class DuckSink : IMonitorDuck
    {
        readonly Action<DateTimeOffset,bool,string> deliver;
        internal DuckSink(Action<DateTimeOffset,bool,string> deliver) { this.deliver = deliver; }
        public int OnVolumeDuckNotification(string id, uint count) { deliver(DateTimeOffset.Now, true, id); return 0; }
        public int OnVolumeUnduckNotification(string id) { deliver(DateTimeOffset.Now, false, id); return 0; }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MonitorPropertyKey { public Guid Category; public uint Key; }
    [ComVisible(true), Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMonitorDevices
    {
        [PreserveSig] int OnDeviceStateChanged(IntPtr deviceId, uint state);
        [PreserveSig] int OnDeviceAdded(IntPtr deviceId);
        [PreserveSig] int OnDeviceRemoved(IntPtr deviceId);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, IntPtr id);
        [PreserveSig] int OnPropertyValueChanged(IntPtr id, MonitorPropertyKey key);
    }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class DeviceSink : IMonitorDevices
    {
        readonly Action discover;
        internal DeviceSink(Action discover) { this.discover = discover; }
        public int OnDeviceStateChanged(IntPtr id, uint state) { discover(); return 0; }
        public int OnDeviceAdded(IntPtr id) { discover(); return 0; }
        public int OnDeviceRemoved(IntPtr id) { discover(); return 0; }
        public int OnDefaultDeviceChanged(int flow, int role, IntPtr id) { discover(); return 0; }
        public int OnPropertyValueChanged(IntPtr id, MonitorPropertyKey key) { discover(); return 0; }
    }
}
