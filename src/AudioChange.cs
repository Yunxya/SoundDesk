using System;

namespace SoundDesk
{
    internal sealed class AudioChange
    {
        [Flags]
        internal enum GeneratedLabel { None = 0, UnnamedDevice = 1, UnknownApp = 2, SystemSounds = 4, Identified = 8 }
        internal GeneratedLabel Labels { get; set; }
        public DateTimeOffset Time { get; set; }
        public DateTimeOffset EndTime { get; set; }
        public long EntryId { get; set; }
        public int Count { get; set; }
        public double? Minimum { get; set; }
        public double? Maximum { get; set; }
        public string DeviceId { get; set; }
        public string DeviceName { get; set; }
        public bool IsCapture { get; set; }
        public string SessionId { get; set; }
        public string Application { get; set; }
        public int ProcessId { get; set; }
        public string Field { get; set; }
        public string Before { get; set; }
        public string After { get; set; }
        public string Source { get; set; }
        internal Guid Context { get; set; }
        internal double? BeforeLevel { get; set; }
        internal double? AfterLevel { get; set; }
        // Raw field readings from the same notification, before the monitor combined them.
        internal AudioChange[] DetailChanges { get; set; }

        // Journal keys and raw readings are shared by both languages, including older databases.
        // Translate generated labels only when rendering a row or exporting it.
        internal string FieldLabel(bool english, bool raw = false)
        {
            if (!english) {
                if (!raw && Field == "通信活动（系统通知）") return "通信活动";
                if (!raw && Field == "应用音量") return "应用主音量";
                return Field;
            }
            switch (Field) {
                case "通信活动（系统通知）": return raw ? "Communications activity (Windows notification)" : "Call activity";
                case "通信降音": return "Communications ducking";
                case "应用音量": return "App volume";
                case "设备主音量": return "Device volume";
                case "设备音量通知": return "Device volume notification";
                case "设备音量": return "Device volume";
                case "设备音量 / 静音": return "Device volume / mute";
                case "应用音量 / 静音": return "App volume / mute";
                case "静音": return "Mute";
                case "声道音量": return "Channel volume";
                case "左声道": return "Left channel";
                case "右声道": return "Right channel";
                case "左右声道": return "Left and right channels";
            }
            return Field != null && Field.StartsWith("声道 ", StringComparison.Ordinal)
                ? "Channel " + Field.Substring(3) : Field;
        }

        internal string ApplicationLabel(bool english)
        {
            if (!english) return Application;
            if (String.IsNullOrEmpty(SessionId)) {
                if (Application == "输入设备") return "Input device";
                if (Application == "输出设备") return "Output device";
            }
            if (Application == "Windows 通信" && (Field == "通信活动（系统通知）" || Field == "通信降音"))
                return "Windows communications";
            if ((Labels & GeneratedLabel.SystemSounds) != 0 || (Labels == GeneratedLabel.None && Application == "系统声音" &&
                (ProcessId == 0 || (SessionId ?? "").IndexOf("|#%b", StringComparison.OrdinalIgnoreCase) >= 0)))
                return "System sounds";
            if ((Labels & GeneratedLabel.UnknownApp) != 0 || (Labels == GeneratedLabel.None &&
                (Application == "应用会话" || (Application == "未识别应用" && ProcessId == 0)))) return "Unknown app";
            return Application;
        }

        internal string DeviceLabel(bool english)
        {
            return english && (Labels & GeneratedLabel.UnnamedDevice) != 0 ? "Unnamed audio device" : DeviceName;
        }

        internal string SourceText(bool english)
        {
            if (!english) return Source;
            switch (Source) {
                case "Windows 通知（来源未提供）": return "Windows reported the change without identifying its source";
                case "Windows 通知": return "Windows notification";
                case "Windows 通信策略": return "Windows communications policy";
                default: return Source;
            }
        }

        internal static string ReadingText(string value, bool english)
        {
            // These strings contain only monitor-generated percentages and state/channel tokens.
            if (!english || String.IsNullOrEmpty(value) || (Char.IsDigit(value[0]) && value.IndexOf(' ') < 0)) return value;
            return value.Replace("无可用声道", "No available channels").Replace("未静音", "Unmuted").Replace("静音", "Muted")
                .Replace("左声道", "Left channel").Replace("右声道", "Right channel").Replace("声道 ", "Channel ")
                .Replace("左 ", "L ").Replace("右 ", "R ").Replace("未知", "Unknown")
                .Replace("活动", "Active").Replace("结束", "Ended");
        }

        internal AudioChange Copy()
        {
            var snapshot = (AudioChange)MemberwiseClone();
            snapshot.DetailChanges = null;
            return snapshot;
        }
    }
}
