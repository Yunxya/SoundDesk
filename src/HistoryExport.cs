using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace SoundDesk
{
    internal static class HistoryExport
    {
        // Keep files readable in Windows spreadsheets and stream rows instead of building
        // a second, potentially large representation of the complete export in memory.
        internal static void WriteCsv(string path, IList<AudioChange> summaries, IList<AudioChange> details)
        {
            WriteCsv(path, summaries, details, L.English);
        }

        internal static void WriteCsv(string path, IList<AudioChange> summaries, IList<AudioChange> details, bool english)
        {
            path = Path.GetFullPath(path);
            if (!String.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase))
                throw new IOException(english ? "Choose a file with the .csv extension." : "请选择扩展名为 .csv 的文件。");
            string temporary = Path.Combine(Path.GetDirectoryName(path), ".sounddesk-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(file, new UTF8Encoding(true), 32768))
                {
                    writer.NewLine = "\r\n";
                    if (english) Line(writer,"Entry type","Start time","End time","Notification count","Direction","Device","App","Process ID","Change",
                        "Before","After","Minimum volume (%)","Maximum volume (%)","Source","Device ID","Audio session ID","Starting volume (%)","Ending volume (%)","Event context");
                    else Line(writer,"记录类型","开始时间","结束时间","通知次数","方向","设备","应用","关联进程 PID","变更项",
                        "变更前","变更后","最低音量 (%)","最高音量 (%)","来源","设备 ID","会话 ID","起始音量 (%)","结束音量 (%)","事件上下文");
                    WriteRows(writer, summaries, english ? "Summary" : "动作摘要", english);
                    WriteRows(writer, details, english ? "Detail" : "逐条明细", english);
                }
                if (File.Exists(path)) File.Replace(temporary,path,null);
                else File.Move(temporary,path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        static void WriteRows(TextWriter writer, IList<AudioChange> events, string kind, bool english)
        {
            // The UI receives newest first. Exports run from earliest to latest in each section.
            for (int i = events.Count - 1; i >= 0; i--)
            {
                var item = events[i];
                string direction = item.IsCapture ? (english ? "Recording" : "录音") : (english ? "Playback" : "播放");
                Line(writer, kind, item.Time.ToString("o",CultureInfo.InvariantCulture), item.EndTime.ToString("o",CultureInfo.InvariantCulture),
                    item.Count.ToString(CultureInfo.InvariantCulture), direction,item.DeviceLabel(english),item.ApplicationLabel(english),
                    item.ProcessId > 0 ? item.ProcessId.ToString(CultureInfo.InvariantCulture) : "",item.FieldLabel(english,true),
                    AudioChange.ReadingText(item.Before,english),AudioChange.ReadingText(item.After,english),
                    Number(item.Minimum),Number(item.Maximum),item.SourceText(english),item.DeviceId,item.SessionId,
                    Number(item.BeforeLevel),Number(item.AfterLevel),item.Context == Guid.Empty ? "" : item.Context.ToString("D"));
            }
        }
        static string Number(double? value) { return value.HasValue ? value.Value.ToString("R",CultureInfo.InvariantCulture) : ""; }
        static void Line(TextWriter writer, params string[] fields)
        {
            writer.WriteLine(String.Join(",", fields.Select(Cell)));
        }
        static string Cell(string value)
        {
            value = value ?? "";
            // Application, device and window labels can contain arbitrary text. Quoting
            // alone does not stop Excel interpreting a leading operator as a formula.
            string candidate = value.TrimStart();
            if ((candidate.Length > 0 && "=+-@＝＋－＠".IndexOf(candidate[0]) >= 0) ||
                (value.Length > 0 && "\t\r\n".IndexOf(value[0]) >= 0)) value = "'" + value;
            return "\"" + value.Replace("\"","\"\"") + "\"";
        }
    }
}
