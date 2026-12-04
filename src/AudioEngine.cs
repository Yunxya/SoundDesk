using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SoundDesk
{
    public sealed class DeviceInfo
    {
        public string Id { get; internal set; }
        public string Name { get; internal set; }
        internal bool IsUnnamed { get; set; }
        public string DisplayName { get { return IsUnnamed ? L.T("未命名音频设备", "Unnamed audio device") : Name; } }
        public bool IsDefault { get; internal set; }
        public bool IsCapture { get; internal set; }
        public override string ToString() { return Name; }
    }

    public sealed class LiveState
    {
        public string DeviceId { get; internal set; }
        public double MasterVolume { get; internal set; }
        public bool MasterMuted { get; internal set; }
        public double[] DeviceChannels { get; internal set; }
        public int UnavailableSessionCount { get; internal set; }
        public List<SessionInfo> Sessions { get; internal set; }
    }

    public sealed class SessionInfo
    {
        public string Id { get; internal set; }
        public string Name { get; internal set; }
        public string ProcessName { get; internal set; }
        public string ProcessPath { get; internal set; }
        public string WindowTitle { get; internal set; }
        public int ProcessId { get; internal set; }
        public bool IsSharedAcrossProcesses { get; internal set; }
        internal bool IsUnknown { get; set; }
        public string DisplayName { get { return IsSystemSounds ? L.T("系统声音", "System sounds") : IsUnknown ? L.T("未识别应用", "Unknown app") : Name; } }
        public bool IsSystemSounds { get; internal set; }
        public bool IsActive { get; internal set; }
        public bool Muted { get; internal set; }
        public double Volume { get; internal set; }
        public double[] Channels { get; internal set; }
        public double? Peak { get; internal set; }
    }

    // Each call owns its COM references on its calling thread. Only managed
    // snapshots leave the engine. Writes resolve an instance ID afresh so a
    // session disappearing during a drag cannot redirect it to another app.
    public static class AudioEngine
    {
        private const int DeviceActive = 1;
        // AUDCLNT_S_NO_SINGLE_PROCESS. The returned PID identifies the creator of a shared session.
        internal const int NoSingleProcess = 0x0889000D;
        private const int EndpointNotFound = unchecked((int)0x80070490);
        private const int DeviceInvalidated = unchecked((int)0x88890004);
        private static readonly object Sync = new object();
        // Windows echoes this opaque value in notifications. It identifies writes
        // from this running copy of SoundDesk without guessing another process's identity.
        private static Guid editContext = Guid.NewGuid();
        private static Guid endpointMasterContext = Guid.NewGuid();
        private static Guid endpointChannelContext = Guid.NewGuid();
        internal static Guid EditContext { get { return editContext; } }
        internal static Guid EndpointMasterContext { get { return endpointMasterContext; } }
        internal static Guid EndpointChannelContext { get { return endpointChannelContext; } }
        internal static bool IsOwnContext(Guid context)
        {
            return context == editContext || context == endpointMasterContext || context == endpointChannelContext;
        }
        private static readonly Dictionary<string, string> FileDisplayNames =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static List<DeviceInfo> GetDevices()
        {
            return GetDevicesForFlow(0);
        }

        internal static List<DeviceInfo> GetDevicesForFlow(int flow)
        {
            lock (Sync)
            {
                using (var scope = new ComScope())
                {
                    var devices = scope.Keep((IMMDeviceEnumerator)new MMDeviceEnumerator());
                    IMMDevice defaultDevice;
                    string defaultId = null;
                    try
                    {
                        devices.GetDefaultAudioEndpoint(flow, 1, out defaultDevice); // eMultimedia
                        scope.Keep(defaultDevice).GetId(out defaultId);
                    }
                    catch (COMException e)
                    {
                        if (e.ErrorCode != EndpointNotFound) throw;
                    }
                    IMMDeviceCollection collection;
                    devices.EnumAudioEndpoints(flow, DeviceActive, out collection);
                    int count;
                    scope.Keep(collection).GetCount(out count);
                    var result = new List<DeviceInfo>();
                    for (int index = 0; index < count; index++)
                    {
                        using (var item = new ComScope())
                        {
                            IMMDevice device;
                            collection.Item(index, out device);
                            string id;
                            item.Keep(device).GetId(out id);
                            string name = GetFriendlyName(device);
                            bool unnamed = String.IsNullOrWhiteSpace(name);
                            result.Add(new DeviceInfo {
                                Id = id, Name = unnamed ? "未命名音频设备" : name, IsUnnamed = unnamed, IsCapture = flow == 1,
                                IsDefault = String.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase)
                            });
                        }
                    }
                    return result;
                }
            }
        }

        private static string GetFriendlyName(IMMDevice device)
        {
            using (var scope = new ComScope())
            {
                IPropertyStore store;
                device.OpenPropertyStore(0, out store);
                var key = new PropertyKey { Format = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 };
                PropVariant value;
                scope.Keep(store).GetValue(ref key, out value);
                try
                {
                    return value.Type == 31 ? Marshal.PtrToStringUni(value.Data) : null;
                }
                finally { PropVariantClear(ref value); }
            }
        }

        public static LiveState Read(string deviceId)
        {
            return WithDevice(deviceId, delegate(IMMDevice device, ComScope scope) {
                var volume = Activate<IAudioEndpointVolume>(device, scope);
                float level;
                bool muted;
                volume.GetMasterVolumeLevelScalar(out level);
                volume.GetMute(out muted);
                var state = new LiveState {
                    DeviceId = deviceId, MasterVolume = level * 100.0, MasterMuted = muted,
                    DeviceChannels = ReadEndpointChannels(volume),
                    Sessions = new List<SessionInfo>()
                };
                var sessions = GetSessionEnumerator(device, scope);
                int count;
                sessions.GetCount(out count);
                for (int index = 0; index < count; index++)
                {
                    using (var item = new ComScope())
                    {
                        try
                        {
                            object session;
                            sessions.GetSession(index, out session);
                            var row = Describe(item.Keep(session));
                            if (row != null) state.Sessions.Add(row);
                        }
                        catch (COMException error)
                        {
                            if (error.ErrorCode == DeviceInvalidated) throw;
                            state.UnavailableSessionCount++;
                        }
                        catch (UnauthorizedAccessException) { state.UnavailableSessionCount++; }
                    }
                }
                return state;
            });
        }

        internal static SessionInfo DescribeForMonitoring(object session)
        {
            lock (Sync) return Describe(session);
        }

        private static SessionInfo Describe(object session)
        {
            var control = (IAudioSessionControl2)session;
            int state;
            control.GetState(out state);
            if (state == 2) return null; // AudioSessionStateExpired
            string id;
            control.GetSessionInstanceIdentifier(out id);
            int pid;
            int processResult = control.GetProcessId(out pid);
            Marshal.ThrowExceptionForHR(processResult);
            int systemResult = control.IsSystemSoundsSession();
            Marshal.ThrowExceptionForHR(systemResult);  // S_FALSE is a successful non-system result.
            bool system = systemResult == 0;
            string displayName;
            if (control.GetDisplayName(out displayName) < 0) displayName = null;
            var simple = (ISimpleAudioVolume)session;
            float volume;
            bool muted;
            simple.GetMasterVolume(out volume);
            simple.GetMute(out muted);
            var info = new SessionInfo {
                Id = id, ProcessId = pid, IsSharedAcrossProcesses = processResult == NoSingleProcess, IsSystemSounds = system, IsActive = state == 1,
                Volume = volume * 100.0, Muted = muted, Channels = ReadChannels(session),
                ProcessName = "", ProcessPath = "", WindowTitle = ""
            };
            var meter = session as IAudioMeterInformation;
            float peak;
            if (meter != null && meter.GetPeakValue(out peak) == 0) info.Peak = peak * 100.0;
            if (pid > 0) PopulateProcess(info);
            if (system) info.Name = "系统声音";
            else if (!String.IsNullOrWhiteSpace(displayName) && !displayName.StartsWith("@", StringComparison.Ordinal))
                info.Name = displayName;
            else if (String.IsNullOrWhiteSpace(info.Name))
            {
                info.IsUnknown = String.IsNullOrWhiteSpace(info.ProcessName);
                info.Name = info.IsUnknown ? "未识别应用" : info.ProcessName;
            }
            return info;
        }

        private static void PopulateProcess(SessionInfo info)
        {
            try
            {
                using (var process = Process.GetProcessById(info.ProcessId))
                {
                    // QueryFullProcessImageName needs only limited query access and
                    // also supports 64-bit processes when the mixer runs as x86.
                    var path = new StringBuilder(1024);
                    int length = path.Capacity;
                    IntPtr handle = OpenProcess(0x1000, false, info.ProcessId);
                    if (handle != IntPtr.Zero)
                    {
                        try
                        {
                            if (QueryFullProcessImageName(handle, 0, path, ref length))
                            {
                                info.ProcessPath = path.ToString();
                                info.ProcessName = Path.GetFileNameWithoutExtension(info.ProcessPath);
                                info.Name = GetFileDisplayName(info.ProcessPath);
                            }
                        }
                        finally { CloseHandle(handle); }
                    }
                    if (String.IsNullOrEmpty(info.ProcessName)) info.ProcessName = process.ProcessName;
                    // GetWindowText sends synchronous WM_GETTEXT to a window in our
                    // own process. Avoid a UI-thread wait while the engine lock is held.
                    if (info.ProcessId != GetCurrentProcessId()) info.WindowTitle = process.MainWindowTitle;
                }
            }
            catch (ArgumentException) { }         // Process exited after the snapshot.
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }             // Protected processes still have adjustable sessions.
        }

        private static string GetFileDisplayName(string path)
        {
            string label;
            if (FileDisplayNames.TryGetValue(path, out label)) return label;
            label = null;
            try
            {
                // Network executables can be unreachable after they start. Avoid
                // contacting remote drives on the polling path.
                string root = Path.GetPathRoot(path);
                if (!String.IsNullOrEmpty(root) && !root.StartsWith(@"\\", StringComparison.Ordinal)
                    && GetDriveType(root) == 3)
                    label = FileVersionInfo.GetVersionInfo(path).FileDescription;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (Win32Exception) { }
            if (FileDisplayNames.Count >= 256) FileDisplayNames.Clear();
            FileDisplayNames[path] = label;
            return label;
        }

        private static double[] ReadChannels(object session)
        {
            var channels = session as IChannelAudioVolume;
            if (channels == null) return new double[0];
            int count;
            if (channels.GetChannelCount(out count) < 0 || count == 0) return new double[0];
            var levels = new float[count];
            if (channels.GetAllVolumes(count, levels) < 0) return new double[0];
            return Array.ConvertAll(levels, level => level * 100.0);
        }

        public static void SetMasterVolume(string deviceId, double value)
        {
            float scalar = ToScalar(value);
            WithDevice(deviceId, (device, scope) => {
                Activate<IAudioEndpointVolume>(device, scope).SetMasterVolumeLevelScalar(scalar, ref endpointMasterContext);
                return true;
            });
        }

        internal static double[] ReadEndpointChannels(IAudioEndpointVolume volume)
        {
            int count;
            int hr = volume.GetChannelCount(out count);
            if (hr == DeviceInvalidated) Marshal.ThrowExceptionForHR(hr);
            if (hr < 0 || count < 1) return new double[0];
            var levels = new double[count];
            for (int i = 0; i < count; i++)
            {
                float level; hr = volume.GetChannelVolumeLevelScalar(i, out level);
                if (hr == DeviceInvalidated) Marshal.ThrowExceptionForHR(hr);
                if (hr < 0) return new double[0]; // Some endpoints offer only a master control.
                levels[i] = level * 100.0;
            }
            return levels;
        }

        public static void SetDeviceChannelVolume(string deviceId, int channel, double value)
        {
            float scalar = ToScalar(value);
            WithDevice(deviceId, (device, scope) => {
                var volume = Activate<IAudioEndpointVolume>(device, scope);
                int count; Marshal.ThrowExceptionForHR(volume.GetChannelCount(out count));
                if (channel < 0 || channel >= count) throw new ArgumentOutOfRangeException("channel");
                volume.SetChannelVolumeLevelScalar(channel, scalar, ref endpointChannelContext);
                return true;
            });
        }

        public static void SetMasterMute(string deviceId, bool muted)
        {
            WithDevice(deviceId, (device, scope) => {
                Activate<IAudioEndpointVolume>(device, scope).SetMute(muted, ref editContext);
                return true;
            });
        }

        public static void SetSessionVolume(string deviceId, string sessionId, double value)
        {
            float scalar = ToScalar(value);
            ChangeSession(deviceId, sessionId,
                session => ((ISimpleAudioVolume)session).SetMasterVolume(scalar, ref editContext));
        }

        public static void SetSessionMute(string deviceId, string sessionId, bool muted)
        {
            ChangeSession(deviceId, sessionId,
                session => ((ISimpleAudioVolume)session).SetMute(muted, ref editContext));
        }

        public static void SetChannelVolume(string deviceId, string sessionId, int channel, double value)
        {
            float scalar = ToScalar(value);
            ChangeSession(deviceId, sessionId, delegate(object session) {
                var channels = session as IChannelAudioVolume;
                if (channels == null) throw new InvalidOperationException(L.T("此项不支持分声道调节。", "Separate channel controls are unavailable."));
                int count;
                Marshal.ThrowExceptionForHR(channels.GetChannelCount(out count));
                if (channel < 0 || channel >= count) throw new ArgumentOutOfRangeException("channel");
                channels.SetChannelVolume(channel, scalar, ref editContext);
            });
        }

        private static void ChangeSession(string deviceId, string sessionId, Action<object> apply)
        {
            if (String.IsNullOrWhiteSpace(sessionId)) throw new ArgumentException(L.T("请先选择要调节的应用。", "Select an app to adjust."), "sessionId");
            WithDevice(deviceId, delegate(IMMDevice device, ComScope scope) {
                var sessions = GetSessionEnumerator(device, scope);
                int count;
                sessions.GetCount(out count);
                bool unreadable = false;
                for (int index = 0; index < count; index++)
                {
                    using (var item = new ComScope())
                    {
                        object session;
                        string id;
                        try
                        {
                            sessions.GetSession(index, out session);
                            ((IAudioSessionControl2)item.Keep(session)).GetSessionInstanceIdentifier(out id);
                        }
                        catch (COMException error)
                        {
                            if (error.ErrorCode == DeviceInvalidated) throw;
                            unreadable = true;
                            continue;
                        }
                        catch (UnauthorizedAccessException) { unreadable = true; continue; }
                        if (!String.Equals(id, sessionId, StringComparison.Ordinal)) continue;
                        int state;
                        ((IAudioSessionControl2)session).GetState(out state);
                        if (state == 2) break;
                        apply(session);
                        return true;
                    }
                }
                throw new InvalidOperationException(unreadable ? L.T("部分应用音量暂时无法读取，请刷新后重试。", "Some app volumes are unavailable. Refresh and try again.")
                    : L.T("这个音量项已关闭，请刷新应用列表。", "This audio session has closed. Refresh the app list."));
            });
        }

        private static float ToScalar(double value)
        {
            if (Double.IsNaN(value) || value < 0 || value > 100)
                throw new ArgumentOutOfRangeException("value", L.T("音量范围为 0 至 100。", "Volume must be between 0 and 100."));
            return (float)(value / 100.0);
        }

        private static T WithDevice<T>(string id, Func<IMMDevice, ComScope, T> use)
        {
            if (String.IsNullOrWhiteSpace(id)) throw new ArgumentException(L.T("请先选择音频设备。", "Select an audio device."), "id");
            lock (Sync)
            {
                using (var scope = new ComScope())
                {
                    try
                    {
                        var enumerator = scope.Keep((IMMDeviceEnumerator)new MMDeviceEnumerator());
                        IMMDevice device;
                        enumerator.GetDevice(id, out device);
                        int state;
                        scope.Keep(device).GetState(out state);
                        if ((state & DeviceActive) == 0) throw new InvalidOperationException(L.T("这台音频设备已断开或停用。", "This audio device is disconnected or disabled."));
                        return use(device, scope);
                    }
                    catch (COMException e)
                    {
                        if (e.ErrorCode == EndpointNotFound || e.ErrorCode == DeviceInvalidated)
                            throw new InvalidOperationException(L.T("Windows 找不到所选的音频设备，请刷新设备列表。", "Windows couldn't find the selected audio device. Refresh the device list."), e);
                        throw;
                    }
                }
            }
        }

        private static IAudioSessionEnumerator GetSessionEnumerator(IMMDevice device, ComScope scope)
        {
            var manager = Activate<IAudioSessionManager2>(device, scope);
            IAudioSessionEnumerator sessions;
            manager.GetSessionEnumerator(out sessions);
            return scope.Keep(sessions);
        }

        private static T Activate<T>(IMMDevice device, ComScope scope) where T : class
        {
            var id = typeof(T).GUID;
            object service;
            device.Activate(ref id, 23, IntPtr.Zero, out service);
            return (T)scope.Keep(service);
        }

        private sealed class ComScope : IDisposable
        {
            private readonly List<object> owned = new List<object>();
            internal T Keep<T>(T item) where T : class { owned.Add(item); return item; }
            public void Dispose()
            {
                for (int index = owned.Count - 1; index >= 0; index--) Marshal.ReleaseComObject(owned[index]);
                owned.Clear();
            }
        }

        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, int processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr process, int flags, System.Text.StringBuilder path, ref int size);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern int GetCurrentProcessId();
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern uint GetDriveType(string root);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PropertyKey { public Guid Format; public int Id; }

    // The PROPVARIANT union holds two pointer-sized words on both x86 and x64.
    [StructLayout(LayoutKind.Sequential)]
    internal struct PropVariant { public ushort Type, Reserved1, Reserved2, Reserved3; public IntPtr Data, Tail; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int flow, int states, out IMMDeviceCollection devices);
        void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        void RegisterEndpointNotificationCallback(IntPtr callback);
        void UnregisterEndpointNotificationCallback(IntPtr callback);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        void GetCount(out int count);
        void Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        void Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        void OpenPropertyStore(int mode, out IPropertyStore store);
        void GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetState(out int state);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        void GetCount(out int count);
        void GetAt(int index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr notify);
        void UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out int count);
        void SetMasterVolumeLevel(float decibels, IntPtr context);
        void SetMasterVolumeLevelScalar(float level, ref Guid context);
        void GetMasterVolumeLevel(out float decibels);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(int index, float decibels, IntPtr context);
        void SetChannelVolumeLevelScalar(int index, float level, ref Guid context);
        void GetChannelVolumeLevel(int index, out float decibels);
        [PreserveSig] int GetChannelVolumeLevelScalar(int index, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionManager2
    {
        void GetAudioSessionControl(IntPtr id, int flags, out IntPtr control);
        void GetSimpleAudioVolume(IntPtr id, int flags, out IntPtr volume);
        void GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        void RegisterSessionNotification(IntPtr callback);
        void UnregisterSessionNotification(IntPtr callback);
        void RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr callback);
        void UnregisterDuckNotification(IntPtr callback);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionEnumerator
    {
        void GetCount(out int count);
        void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionControl2
    {
        void GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr context);
        void GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        void SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr context);
        void GetGroupingParam(out Guid grouping);
        void SetGroupingParam(ref Guid grouping, IntPtr context);
        void RegisterAudioSessionNotification(IntPtr callback);
        void UnregisterAudioSessionNotification(IntPtr callback);
        void GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out int id);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISimpleAudioVolume
    {
        void SetMasterVolume(float value, ref Guid context);
        void GetMasterVolume(out float value);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }

    [ComImport, Guid("1C158861-B533-4B30-B1CF-E853E51C59B8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IChannelAudioVolume
    {
        [PreserveSig] int GetChannelCount(out int count);
        void SetChannelVolume(int index, float volume, ref Guid context);
        void GetChannelVolume(int index, out float volume);
        void SetAllVolumes(int count, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] float[] levels, IntPtr context);
        [PreserveSig] int GetAllVolumes(int count, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] float[] levels);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioMeterInformation { [PreserveSig] int GetPeakValue(out float peak); }
}
