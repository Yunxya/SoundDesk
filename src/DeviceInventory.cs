using System;
using System.Collections.Generic;
using System.Linq;

namespace SoundDesk
{
    internal sealed class InventoryRow
    {
        internal DeviceInfo Device;
        public DeviceInfo Endpoint { get { return Device; } }
        public string ObjectName { get; internal set; }
        public string Detail { get; internal set; }
        public string Status { get; internal set; }
        public string Volume { get; internal set; }
        public string Channels { get; internal set; }
        public string SessionId { get; internal set; }
        public string ProcessName { get; internal set; }
        public string WindowTitle { get; internal set; }
        public string Error { get; internal set; }
        internal int UnavailableSessions { get; set; }
        public string StatusDetail { get { return String.IsNullOrWhiteSpace(Error) ? Status : Error; } }
        public bool IsSession { get { return SessionId != null; } }
        public string Kind { get { return IsSession ? L.T("应用", "App") : L.T("设备", "Device"); } }
        public string GroupLabel { get { return (Device.IsCapture ? L.T("录音", "Recording") : L.T("播放", "Playback")) + "  /  " + Device.DisplayName; } }
        public string GroupToolTip { get { return GroupLabel + "\n" + Device.Id; } }
    }

    internal static class DeviceInventory
    {
        internal static List<DeviceInfo> GetDevices()
        {
            var devices = AudioEngine.GetDevices();
            devices.AddRange(AudioEngine.GetDevicesForFlow(1));
            return devices;
        }

        internal static List<InventoryRow> Read()
        {
            var rows = new List<InventoryRow>();
            foreach (var device in GetDevices().OrderBy(d => d.IsCapture).ThenByDescending(d => d.IsDefault).ThenBy(d => d.DisplayName))
            {
                var endpoint = new InventoryRow { Device = device, ObjectName = device.DisplayName, Volume = "—", Channels = "—",
                    Status = L.T("可用", "Available"), Detail = device.IsDefault
                        ? (device.IsCapture ? L.T("系统默认录音设备", "Default recording device") : L.T("系统默认播放设备", "Default playback device"))
                        : (device.IsCapture ? L.T("录音设备", "Recording device") : L.T("播放设备", "Playback device")) };
                rows.Add(endpoint);
                LiveState state;
                try { state = AudioEngine.Read(device.Id); }
                catch (Exception error)
                {
                    // The endpoint may be unplugged or its session service inaccessible during enumeration.
                    endpoint.Status = L.T("无法读取", "Unavailable");
                    endpoint.Error = error.Message;
                    continue;
                }
                endpoint.Status = state.MasterMuted ? L.T("静音", "Muted") : L.T("可用", "Available");
                endpoint.Volume = Percent(state.MasterVolume);
                endpoint.Channels = ChannelText(state.DeviceChannels);
                endpoint.UnavailableSessions = state.UnavailableSessionCount;
                if (state.UnavailableSessionCount > 0)
                    endpoint.Detail += L.F(" · {0} 项应用音量暂时无法读取", " · App volumes unavailable: {0}", state.UnavailableSessionCount);
                foreach (var session in state.Sessions.OrderBy(s => s.DisplayName).ThenBy(s => s.ProcessId))
                {
                    string label = session.IsSystemSounds ? "Windows" : session.ProcessId == 0 ? L.T("未提供进程编号", "Process ID unavailable") : "PID " + session.ProcessId;
                    if (!session.IsSystemSounds && !String.IsNullOrWhiteSpace(session.ProcessName))
                        label = session.ProcessName + " · " + label;
                    if (session.IsSharedAcrossProcesses) label = L.F("多个程序共用 · {0}", "Shared by multiple apps · {0}", label);
                    rows.Add(new InventoryRow { Device = device, ObjectName = session.DisplayName, SessionId = session.Id,
                        Detail = label, ProcessName = session.ProcessName, WindowTitle = session.WindowTitle,
                        Status = session.Muted ? L.T("静音", "Muted") : session.IsActive ? (device.IsCapture ? L.T("录音中", "Recording") : L.T("播放中", "Playing")) : L.T("空闲", "Idle"),
                        Volume = Percent(session.Volume), Channels = ChannelText(session.Channels) });
                }
            }
            return rows;
        }

        private static string Percent(double value) { return value.ToString("0.##") + "%"; }

        internal static string ChannelText(double[] channels)
        {
            if (channels == null || channels.Length == 0) return "—";
            if (channels.Length == 1) return L.F("1 个可调声道  {0}", "1 channel  {0}", Percent(channels[0]));
            if (channels.Length == 2) return L.F("左 {0}  /  右 {1}", "L {0}  /  R {1}", Percent(channels[0]), Percent(channels[1]));
            return String.Join("  /  ", channels.Select((v, i) => L.F("声道 {0}  {1}", "Channel {0}  {1}", i + 1, Percent(v))));
        }
    }
}
