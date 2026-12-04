using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace SoundDesk
{
    public sealed class SavedRecord
    {
        internal SavedRecord() { }
        public string Key { get; internal set; }
        public string Name { get; internal set; }
        public string DeviceName { get; internal set; }
        public string DeviceId { get; internal set; }
        public string AppPath { get; internal set; }
        public double? Volume { get; internal set; }
        public double? Left { get; internal set; }
        public double? Right { get; internal set; }
        public bool? Muted { get; internal set; }
        public bool CanEdit { get { return String.IsNullOrEmpty(ReadOnlyReason); } }
        public bool CanRestore { get; internal set; }
        public string ReadOnlyReason { get; internal set; }
        internal string Identity;
        internal string ProcessName;
        internal SavedValues Values;
    }

    // These are the three exact serialized PROPVARIANT layouts verified on Windows 11.
    // Other shapes remain visible to the user, but are never rewritten.
    internal static class SavedFormat
    {
        private static bool Matches(byte[] data, int size, byte type, bool array)
        {
            if (data == null || data.Length != size || data[0] != type) return false;
            for (int i = 1; i < size; i++)
            {
                if (array && i >= 24) break;
                if (!array && i >= 8 && i < (type == 11 ? 10 : 12)) continue;
                int expected = array && i == 1 ? 32 : array && i == 8 ? 24 : 0;
                if (data[i] != expected) return false;
            }
            return true;
        }

        private static double? Percent(byte[] data, int offset)
        {
            double scalar = BitConverter.ToSingle(data, offset);
            return scalar >= 0 && scalar <= 1 ? (double?)(scalar * 100) : null;
        }

        internal static double? ReadVolume(byte[] data)
        {
            return Matches(data, 24, 4, false) ? Percent(data, 8) : null;
        }

        internal static double? ReadChannel(byte[] data, int channel)
        {
            if (!Matches(data, 32, 4, true) || (channel != 0 && channel != 1)) return null;
            return Percent(data, 24 + channel * 4);
        }

        internal static bool? ReadMute(byte[] data)
        {
            if (!Matches(data, 24, 11, false)) return null;
            short value = BitConverter.ToInt16(data, 8);
            return value == 0 ? (bool?)false : value == -1 ? (bool?)true : null;
        }

        internal static void PutPercent(byte[] bytes, int offset, double percent)
        {
            if (!(percent >= 0 && percent <= 100)) throw new ArgumentOutOfRangeException("percent", L.T("音量须在 0% 到 100% 之间。", "Volume must be between 0% and 100%."));
            Buffer.BlockCopy(BitConverter.GetBytes((float)(percent / 100)), 0, bytes, offset, 4);
        }
    }

    internal sealed class SavedValues
    {
        internal readonly byte[] Master;
        internal readonly byte[] Channels;
        internal readonly byte[] Mute;

        private SavedValues(byte[] master, byte[] channels, byte[] mute)
        {
            Master = master; Channels = channels; Mute = mute;
        }

        internal static SavedValues Read(RegistryKey properties)
        {
            return new SavedValues(properties.GetValue("3") as byte[], properties.GetValue("4") as byte[],
                                   properties.GetValue("5") as byte[]);
        }

        internal bool IsKnown
        {
            get { return SavedFormat.ReadVolume(Master).HasValue && SavedFormat.ReadChannel(Channels, 0).HasValue
                      && SavedFormat.ReadChannel(Channels, 1).HasValue && SavedFormat.ReadMute(Mute).HasValue; }
        }

        internal byte[] Pack()
        {
            if (!IsKnown) throw new InvalidDataException(L.T("目前只能查看这种格式的音量记录。", "This saved volume format is read-only."));
            return Master.Concat(Channels).Concat(Mute).ToArray();
        }

        internal static SavedValues Unpack(byte[] saved)
        {
            if (saved == null || saved.Length != 80) throw new InvalidDataException(L.T("找不到可用的备份。", "No usable backup was found."));
            var values = new SavedValues(saved.Take(24).ToArray(), saved.Skip(24).Take(32).ToArray(), saved.Skip(56).ToArray());
            if (!values.IsKnown) throw new InvalidDataException(L.T("备份格式无法验证。", "The backup format could not be verified."));
            return values;
        }

        internal SavedValues WithLevels(double volume, double left, double right, bool muted)
        {
            var result = Unpack(Pack());
            SavedFormat.PutPercent(result.Master, 8, volume);
            SavedFormat.PutPercent(result.Channels, 24, left);
            SavedFormat.PutPercent(result.Channels, 28, right);
            Buffer.BlockCopy(BitConverter.GetBytes(muted ? (short)-1 : (short)0), 0, result.Mute, 8, 2);
            return result;
        }

        internal void WriteChanges(RegistryKey key, SavedValues previous)
        {
            if (!Master.SequenceEqual(previous.Master)) key.SetValue("3", Master, RegistryValueKind.Binary);
            if (!Channels.SequenceEqual(previous.Channels)) key.SetValue("4", Channels, RegistryValueKind.Binary);
            if (!Mute.SequenceEqual(previous.Mute)) key.SetValue("5", Mute, RegistryValueKind.Binary);
        }
    }

    public static class SavedAudio
    {
        internal const string Store = @"Software\Microsoft\Internet Explorer\LowRegistry\Audio\PolicyConfig\PropertyStore";
        internal const string Group = "{219ED5A0-9CBF-4F3A-B927-37C9E5C5F14F}";
        private const string UndoStore = @"Software\SoundDesk\SavedAudio\Undo";

        public static List<SavedRecord> Read()
        {
            return ReadStore(Store, UndoStore, DeviceLabels());
        }

        public static void Apply(SavedRecord record, double volume, double left, double right, bool muted)
        {
            RequireEditable(record);
            Change(Store, UndoStore, record, record.Values.WithLevels(volume, left, right, muted));
        }

        public static void Restore(SavedRecord record)
        {
            RequireEditable(record);
            Change(Store, UndoStore, record, null);
        }

        private static void RequireEditable(SavedRecord record)
        {
            if (record == null) throw new ArgumentNullException("record");
            if (!record.CanEdit) throw new InvalidOperationException(record.ReadOnlyReason);
        }

        internal static List<SavedRecord> ReadStore(string path, string undoPath, Dictionary<string, string> deviceLabels)
        {
            var result = new List<SavedRecord>();
            var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try { running.Add(process.ProcessName); }
                    catch (InvalidOperationException) { }
                    catch (Win32Exception) { }
                }
            }
            RegistryKey undo = null;
            bool backupAccessDenied = false;
            try { undo = Registry.CurrentUser.OpenSubKey(undoPath); }
            catch (UnauthorizedAccessException) { backupAccessDenied = true; }
            catch (SecurityException) { backupAccessDenied = true; }
            using (var backups = undo)
            using (var root = Registry.CurrentUser.OpenSubKey(path))
            {
                if (root == null) return result;
                foreach (string key in root.GetSubKeyNames())
                {
                    try
                    {
                        using (var entry = root.OpenSubKey(key))
                        using (var props = entry == null ? null : entry.OpenSubKey(Group))
                        {
                            if (props == null) continue;
                            var id = entry.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                            if (String.IsNullOrEmpty(id)) continue;
                            var row = Describe(key, id, SavedValues.Read(props), running, deviceLabels);
                            if (row.CanEdit && backupAccessDenied) row.ReadOnlyReason = L.T("当前账户无法读取音量备份，仅支持查看。", "This account cannot read the volume backup. The entry is read-only.");
                            if (row.CanEdit && backups != null)
                            {
                                var backup = backups.GetValue(BackupName(row)) as byte[];
                                row.CanRestore = BackupMatches(backup, row.Values.Pack());
                            }
                            result.Add(row);
                        }
                    }
                    catch (IOException) { /* A policy record can disappear while we enumerate. */ }
                }
            }
            return result.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                         .ThenBy(x => x.DeviceName, StringComparer.CurrentCultureIgnoreCase)
                         .ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static SavedRecord Describe(string key, string identity, SavedValues values, HashSet<string> running, Dictionary<string, string> labels)
        {
            int pipe = identity.IndexOf('|');
            string device = pipe >= 0 ? identity.Substring(0, pipe) : "";
            string session = pipe >= 0 ? identity.Substring(pipe + 1) : identity;
            int marker = session.LastIndexOf("%b", StringComparison.OrdinalIgnoreCase);
            Guid sessionId;
            bool hasGuid = marker >= 0 && Guid.TryParseExact(session.Substring(marker + 2), "B", out sessionId);
            string app = hasGuid ? session.Substring(0, marker) : session;
            string name = app.Substring(app.LastIndexOf('\\') + 1);
            string processName = null;
            if (hasGuid && !String.IsNullOrEmpty(device) && app.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase) &&
                name.Length > 4 && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                processName = name.Substring(0, name.Length - 4);
            string label;
            if (!labels.TryGetValue(HardwareFamily(device), out label) || String.IsNullOrEmpty(label))
                label = String.IsNullOrEmpty(device) ? L.T("未识别设备", "Unknown device") : device;
            else if (device.IndexOf("bthenum#", StringComparison.OrdinalIgnoreCase) >= 0) label += L.T(" · 蓝牙", " · Bluetooth");
            else if (device.IndexOf("usb#", StringComparison.OrdinalIgnoreCase) >= 0) label += " · USB";
            return new SavedRecord
            {
                Key = key, Identity = identity, DeviceName = label, DeviceId = device, AppPath = app, ProcessName = processName,
                Name = app == "#" ? L.T("系统声音", "System sounds") : String.IsNullOrEmpty(name) ? L.T("未识别应用", "Unknown app") : name,
                Values = values, Volume = SavedFormat.ReadVolume(values.Master), Muted = SavedFormat.ReadMute(values.Mute),
                Left = SavedFormat.ReadChannel(values.Channels, 0), Right = SavedFormat.ReadChannel(values.Channels, 1),
                ReadOnlyReason = !values.IsKnown ? L.T("目前只能查看这种格式的音量记录。", "This saved volume format is read-only.") :
                    processName == null ? L.T("无法确定这条记录属于哪个应用，只能查看。", "The app could not be identified. This entry is read-only.") :
                    running.Contains(processName) ? L.T("请先彻底退出这个应用，再刷新页面修改默认音量。", "Quit the app completely, then refresh this page to edit its saved volume.") : ""
            };
        }

        // The saved device URI can omit the instance segment that appears in endpoint properties.
        // Resolve a hardware family only when every matching render endpoint agrees on its name.
        private static string HardwareFamily(string value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            int bus = value.IndexOf('#');
            if (bus < 0) return value;
            int end = value.IndexOf('#', bus + 1);
            return end >= 0 ? value.Substring(0, end) : value;
        }

        private static Dictionary<string, string> DeviceLabels()
        {
            var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render"))
            {
                if (root == null) return labels;
                foreach (string device in root.GetSubKeyNames())
                using (var props = root.OpenSubKey(device + @"\Properties"))
                {
                    if (props == null) continue;
                    var caption = props.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6") as string;
                    if (String.IsNullOrWhiteSpace(caption)) continue;
                    foreach (var prop in new[] {"{b3f8fa53-0004-438e-9003-51a46e139bfc},11", "{233164c8-1b2c-4c7d-bc68-b671687a2567},1"})
                    {
                        string family = HardwareFamily(props.GetValue(prop) as string);
                        if (family.Length == 0) continue;
                        string prior;
                        if (labels.TryGetValue(family, out prior) && prior != caption) labels[family] = "";
                        else labels[family] = caption;
                    }
                }
            }
            return labels;
        }

        private static string BackupName(SavedRecord row)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(row.Key + "\0" + row.Identity))).Replace("-", "");
        }

        private static bool BackupMatches(byte[] backup, byte[] current)
        {
            if (backup == null || backup.Length != 160 || !backup.Skip(80).SequenceEqual(current)) return false;
            try { SavedValues.Unpack(backup.Take(80).ToArray()); return true; }
            catch (InvalidDataException) { return false; }
        }

        private static void EnsureExited(string processName)
        {
            var processes = Process.GetProcessesByName(processName);
            foreach (var process in processes) process.Dispose();
            if (processes.Length != 0) throw new InvalidOperationException(L.T("应用正在运行。请彻底退出后刷新「默认音量」。", "The app is running. Quit it completely, then refresh Saved volumes."));
        }

        internal static void Change(string path, string undoPath, SavedRecord row, SavedValues next)
        {
            RequireEditable(row);
            EnsureExited(row.ProcessName);
            byte[] before = row.Values.Pack();
            string entryPath = path + "\\" + row.Key;
            string backupName = BackupName(row);
            using (var tx = RegistryTransaction.Begin())
            using (var identity = tx.Open(entryPath, false, false))
            using (var props = tx.Open(entryPath + "\\" + Group, true, false))
            {
                if (!String.Equals(identity.GetValue("") as string, row.Identity, StringComparison.Ordinal) ||
                    !SavedValues.Read(props).Pack().SequenceEqual(before))
                    throw new InvalidOperationException(L.T("Windows 已更新这条记录。请刷新后再试。", "Windows updated this entry. Refresh and try again."));
                if (next != null && next.Pack().SequenceEqual(before)) return;
                using (var undo = tx.Open(undoPath, true, next != null))
                {
                    if (next == null)
                    {
                        var backup = undo.GetValue(backupName) as byte[];
                        if (!BackupMatches(backup, before)) throw new InvalidOperationException(L.T("当前值与上次写入不一致，无法撤销。", "The saved volume has changed since the last edit. The backup cannot be restored."));
                        next = SavedValues.Unpack(backup.Take(80).ToArray());
                        undo.DeleteValue(backupName);
                    }
                    else undo.SetValue(backupName, before.Concat(next.Pack()).ToArray(), RegistryValueKind.Binary);
                    next.WriteChanges(props, row.Values);
                    if (!SavedValues.Read(props).Pack().SequenceEqual(next.Pack())) throw new IOException(L.T("未能确认音量已保存，请刷新后检查。", "Couldn’t confirm that the volume was saved. Refresh to check."));
                    EnsureExited(row.ProcessName);
                }
                tx.Commit();
            }
        }
    }

    // KTM aborts the transaction when an uncommitted handle closes. Including the backup in
    // the same transaction avoids partial multi-value writes or a backup surviving a failed edit.
    internal sealed class RegistryTransaction : IDisposable
    {
        private readonly SafeFileHandle handle;
        private static readonly IntPtr CurrentUser = new IntPtr(unchecked((int)0x80000001));
        private RegistryTransaction(SafeFileHandle handle) { this.handle = handle; }

        internal static RegistryTransaction Begin()
        {
            var tx = CreateTransaction(IntPtr.Zero, IntPtr.Zero, 0, 0, 0, 5000, "SoundDesk saved audio");
            if (tx.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                tx.Dispose();
                throw new Win32Exception(error);
            }
            return new RegistryTransaction(tx);
        }

        internal RegistryKey Open(string path, bool writable, bool create)
        {
            SafeRegistryHandle key;
            int rights = writable ? 3 : 1; // KEY_QUERY_VALUE plus KEY_SET_VALUE when editing.
            int result = create
                ? RegCreateKeyTransactedW(CurrentUser, path, 0, null, 0, rights, IntPtr.Zero, out key, IntPtr.Zero, handle, IntPtr.Zero)
                : RegOpenKeyTransactedW(CurrentUser, path, 0, rights, out key, handle, IntPtr.Zero);
            if (result != 0)
            {
                if (key != null) key.Dispose();
                throw new Win32Exception(result, L.T("暂时无法修改这条音量记录。请刷新后重试。", "Couldn’t update this volume entry. Refresh and try again.") + " (" + result + ")");
            }
            try { return RegistryKey.FromHandle(key); }
            catch { key.Dispose(); throw; }
        }

        internal void Commit()
        {
            if (!CommitTransaction(handle)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public void Dispose() { handle.Dispose(); }

        [DllImport("KtmW32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateTransaction(IntPtr attributes, IntPtr unit, int options, int isolation,
            int isolationFlags, int timeout, string description);
        [DllImport("KtmW32.dll", SetLastError = true)]
        private static extern bool CommitTransaction(SafeFileHandle transaction);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int RegOpenKeyTransactedW(IntPtr parent, string path, int options, int access,
            out SafeRegistryHandle key, SafeFileHandle transaction, IntPtr extended);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int RegCreateKeyTransactedW(IntPtr parent, string path, int reserved, string keyClass, int options,
            int access, IntPtr attributes, out SafeRegistryHandle key, IntPtr disposition, SafeFileHandle transaction, IntPtr extended);
    }
}
