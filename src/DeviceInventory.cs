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
        public string Kind { get { return IsSession ? "应用" : "设备"; } }
        public string GroupLabel { get { return (Device.IsCapture ? "录音" : "播放") + "  /  " + Device.Name; } }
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
            foreach (var device in GetDevices().OrderBy(d => d.IsCapture).ThenByDescending(d => d.IsDefault).ThenBy(d => d.Name))
            {
                var endpoint = new InventoryRow { Device = device, ObjectName = device.Name, Volume = "—", Channels = "—",
                    Status = "可用", Detail = (device.IsDefault ? "系统默认" : "") + (device.IsCapture ? "录音设备" : "播放设备") };
                rows.Add(endpoint);
                LiveState state;
                try { state = AudioEngine.Read(device.Id); }
                catch (Exception error)
                {
                    // The endpoint may be unplugged or its session service inaccessible during enumeration.
                    endpoint.Status = "无法读取";
                    endpoint.Error = error.Message;
                    continue;
                }
                endpoint.Status = state.MasterMuted ? "静音" : "可用";
                endpoint.Volume = Percent(state.MasterVolume);
                endpoint.Channels = ChannelText(state.DeviceChannels);
                endpoint.UnavailableSessions = state.UnavailableSessionCount;
                if (state.UnavailableSessionCount > 0)
                    endpoint.Detail += " · " + state.UnavailableSessionCount + " 项应用音量暂时无法读取";
                foreach (var session in state.Sessions.OrderBy(s => s.Name).ThenBy(s => s.ProcessId))
                {
                    string label = session.IsSystemSounds ? "Windows" : session.ProcessId == 0 ? "未提供进程编号" : "PID " + session.ProcessId;
                    if (!session.IsSystemSounds && !String.IsNullOrWhiteSpace(session.ProcessName))
                        label = session.ProcessName + " · " + label;
                    if (session.IsSharedAcrossProcesses) label = "多个程序共用 · " + label;
                    rows.Add(new InventoryRow { Device = device, ObjectName = session.Name, SessionId = session.Id,
                        Detail = label, ProcessName = session.ProcessName, WindowTitle = session.WindowTitle,
                        Status = session.Muted ? "静音" : session.IsActive ? (device.IsCapture ? "录音中" : "播放中") : "空闲",
                        Volume = Percent(session.Volume), Channels = ChannelText(session.Channels) });
                }
            }
            return rows;
        }

        private static string Percent(double value) { return value.ToString("0.##") + "%"; }

        internal static string ChannelText(double[] channels)
        {
            if (channels == null || channels.Length == 0) return "—";
            if (channels.Length == 1) return "1 个可调声道  " + Percent(channels[0]);
            if (channels.Length == 2) return "左 " + Percent(channels[0]) + "  /  右 " + Percent(channels[1]);
            return String.Join("  /  ", channels.Select((v, i) => "声道 " + (i + 1) + "  " + Percent(v)));
        }
    }
}
