using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;

namespace SoundDesk
{
    internal sealed class ProfileItem
    {
        public string DeviceId, DeviceName, SessionId, Name, ProcessPath;
        public bool Capture, Muted, InstanceOnly;
        public double Volume;
        public double[] Channels;
        public bool IsSession { get { return !String.IsNullOrEmpty(SessionId); } }
    }

    internal sealed class VolumeSnapshot
    {
        public readonly List<ProfileItem> Items = new List<ProfileItem>();
        public readonly List<string> Warnings = new List<string>();
    }

    internal sealed class ProfileMatch
    {
        public ProfileItem Saved, Current;
        public string Reason;
        public string Device { get { return (Current ?? Saved).DeviceName; } }
        public string ObjectName { get { return Saved.IsSession ? "应用 · " + (Current ?? Saved).Name : Saved.Capture ? "录音设备" : "播放设备"; } }
        public string Target { get { return Saved.Volume.ToString("0.##") + "%" + (Saved.Muted ? " · 静音" : " · 未静音"); } }
        public string ChannelText { get { return DeviceInventory.ChannelText(Saved.Channels); } }
        public string Result { get { return Current != null ? "可恢复" : Reason; } }
    }

    internal sealed class ProfileReport
    {
        public int Applied, Skipped, Failed;
        public readonly List<string> Notes = new List<string>();
    }

    internal static class VolumeProfiles
    {
        internal static VolumeSnapshot Capture()
        {
            var snapshot = new VolumeSnapshot();
            foreach (var device in DeviceInventory.GetDevices())
            {
                LiveState state;
                try { state = AudioEngine.Read(device.Id); }
                catch (Exception e) { snapshot.Warnings.Add(device.Name + " · " + e.Message); continue; }
                snapshot.Items.Add(new ProfileItem { DeviceId=device.Id, DeviceName=device.Name, Name=device.Name, Capture=device.IsCapture,
                    Volume=state.MasterVolume, Muted=state.MasterMuted, Channels=state.DeviceChannels ?? new double[0] });
                foreach (var session in state.Sessions)
                    snapshot.Items.Add(new ProfileItem { DeviceId=device.Id, DeviceName=device.Name, Name=session.Name, Capture=device.IsCapture,
                        SessionId=session.Id, ProcessPath=session.ProcessPath, InstanceOnly=session.IsSharedAcrossProcesses, Volume=session.Volume, Muted=session.Muted,
                        Channels=session.Channels ?? new double[0] });
                if (state.UnavailableSessionCount > 0) snapshot.Warnings.Add(device.Name + " · 有 " + state.UnavailableSessionCount + " 项应用音量暂时无法读取。");
            }
            return snapshot;
        }

        internal static void Save(string path, IList<ProfileItem> items)
        {
            if (items.Count == 0) throw new InvalidDataException("没有可保存的设备或应用音量。");
            string target = Path.GetFullPath(path);
            string temp = Path.Combine(Path.GetDirectoryName(target), "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var writer = XmlWriter.Create(temp,new XmlWriterSettings { Indent=true, CheckCharacters=true }))
                {
                    writer.WriteStartElement("sounddesk"); writer.WriteAttributeString("version","1");
                    foreach (var item in items)
                    {
                        writer.WriteStartElement(item.IsSession ? "session" : "endpoint");
                        writer.WriteAttributeString("device",item.DeviceId); writer.WriteAttributeString("deviceName",item.DeviceName);
                        writer.WriteAttributeString("capture",XmlConvert.ToString(item.Capture)); writer.WriteAttributeString("name",item.Name);
                        writer.WriteAttributeString("id",item.SessionId ?? ""); writer.WriteAttributeString("processPath",item.ProcessPath ?? "");
                        if (item.IsSession) writer.WriteAttributeString("instanceOnly",XmlConvert.ToString(item.InstanceOnly));
                        writer.WriteAttributeString("volume",XmlConvert.ToString(item.Volume)); writer.WriteAttributeString("mute",XmlConvert.ToString(item.Muted));
                        foreach (double value in item.Channels) writer.WriteElementString("channel",XmlConvert.ToString(value));
                        writer.WriteEndElement();
                    }
                    writer.WriteEndElement();
                }
                // Validate the bytes that will actually become the user's profile before replacing an existing file.
                Load(temp);
                if (File.Exists(target)) File.Replace(temp,target,null); else File.Move(temp,target);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        internal static List<ProfileItem> Load(string path)
        {
            var xml = new XmlDocument { XmlResolver=null };
            var settings = new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null, MaxCharactersInDocument=4*1024*1024 };
            using (var reader = XmlReader.Create(path,settings)) xml.Load(reader);
            var root = xml.DocumentElement;
            if (root == null || root.Name != "sounddesk" || root.GetAttribute("version") != "1")
                throw new InvalidDataException("无法读取这个文件。请选择版本 1 的 SoundDesk 声音方案。");
            var items = new List<ProfileItem>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in root.ChildNodes.OfType<XmlElement>())
            {
                var item = new ProfileItem { DeviceId=element.GetAttribute("device"), DeviceName=element.GetAttribute("deviceName"),
                    Name=element.GetAttribute("name"), SessionId=element.GetAttribute("id"), ProcessPath=element.GetAttribute("processPath"),
                    Capture=XmlConvert.ToBoolean(element.GetAttribute("capture")), Muted=XmlConvert.ToBoolean(element.GetAttribute("mute")),
                    Volume=Level(element.GetAttribute("volume")) };
                if (element.Name != (item.IsSession ? "session" : "endpoint") || String.IsNullOrWhiteSpace(item.DeviceId) ||
                    !keys.Add(item.DeviceId + "\0" + item.SessionId) || items.Count >= 4096)
                    throw new InvalidDataException("方案中有重复的记录，或有记录缺少有效的类型或设备编号。");
                // Older v1 files did not record whether the PID was the sole owning process.
                item.InstanceOnly = item.IsSession && (!element.HasAttribute("instanceOnly") || XmlConvert.ToBoolean(element.GetAttribute("instanceOnly")));
                var channels = element.ChildNodes.OfType<XmlElement>().ToList();
                if (channels.Count > 256 || channels.Any(c=>c.Name!="channel")) throw new InvalidDataException("声道格式无效。");
                item.Channels = channels.Select(c=>Level(c.InnerText)).ToArray();
                if (String.IsNullOrEmpty(item.DeviceName)) item.DeviceName = item.DeviceId;
                if (String.IsNullOrEmpty(item.Name)) item.Name = item.DeviceName;
                items.Add(item);
            }
            if (items.Count == 0) throw new InvalidDataException("这份方案没有保存任何音量。");
            return items;
        }

        static double Level(string input)
        {
            double value;
            if (!Double.TryParse(input,NumberStyles.Float,CultureInfo.InvariantCulture,out value) || !(value >= 0 && value <= 100))
                throw new InvalidDataException("方案中的音量须在 0 到 100 之间。");
            return value;
        }

        static bool SameDevice(ProfileItem a, ProfileItem b)
        {
            return a.Capture == b.Capture && String.Equals(a.DeviceId,b.DeviceId,StringComparison.Ordinal);
        }
        static bool SamePath(ProfileItem a, ProfileItem b)
        {
            return !String.IsNullOrWhiteSpace(a.ProcessPath) && String.Equals(a.ProcessPath,b.ProcessPath,StringComparison.OrdinalIgnoreCase);
        }

        internal static List<ProfileMatch> Match(IList<ProfileItem> saved, IList<ProfileItem> current)
        {
            var result = new List<ProfileMatch>();
            foreach (var item in saved)
            {
                var match = new ProfileMatch { Saved=item, Reason="设备不可用" };
                var candidates = current.Where(c=>SameDevice(c,item) && c.IsSession == item.IsSession).ToList();
                var exact = candidates.Where(c=>!item.IsSession || String.Equals(c.SessionId,item.SessionId,StringComparison.Ordinal)).ToList();
                if (exact.Count == 1) match.Current = exact[0];
                else if (item.IsSession)
                {
                    var samePath = candidates.Where(c=>SamePath(c,item)).ToList();
                    int originalCount = saved.Count(c=>c.IsSession && SameDevice(c,item) && SamePath(c,item));
                    if (item.InstanceOnly || samePath.Any(c => c.InstanceOnly))
                        match.Reason = "找不到保存时的音量项";
                    else if (exact.Count == 0 && samePath.Count == 1 && originalCount == 1) match.Current = samePath[0];
                    else match.Reason = samePath.Count > 1 || exact.Count > 1 || originalCount > 1 ? "有多个音量项，无法确认是哪一个" : "应用已退出或暂时无法读取";
                }
                if (match.Current != null && match.Current.Channels.Length != item.Channels.Length)
                {
                    match.Current = null; match.Reason = "声道数量已变化";
                }
                result.Add(match);
            }
            // An exact match and a path match from different saved records must never target the same session.
            foreach (var duplicate in result.Where(m=>m.Current!=null).GroupBy(m=>m.Current).Where(g=>g.Count()>1).ToList())
                foreach (var m in duplicate) { m.Current=null; m.Reason="方案中有多条记录对应同一音量项"; }
            return result;
        }

        internal static ProfileReport Restore(IList<ProfileMatch> preview, VolumeSnapshot now, Action<ProfileItem,ProfileItem> apply)
        {
            var report = new ProfileReport();
            report.Notes.AddRange(now.Warnings);
            var fresh = Match(preview.Select(m=>m.Saved).ToList(),now.Items);
            for (int i=0;i<preview.Count;i++)
            {
                var before=preview[i]; var after=fresh[i];
                var label=before.Device + " / " + before.ObjectName;
                if (before.Current == null || after.Current == null || before.Current.SessionId != after.Current.SessionId)
                {
                    report.Skipped++;
                    string why = before.Current == null ? before.Reason : after.Current == null ? after.Reason : "预览后应用的音量项已更换";
                    report.Notes.Add(label + " · 已跳过，" + why);
                    continue;
                }
                try { apply(before.Saved,after.Current); report.Applied++; }
                catch (Exception error) { report.Failed++; report.Notes.Add(label + " · 恢复中断，部分设置可能已经生效。" + error.Message); }
            }
            return report;
        }

        internal static void Apply(ProfileItem target, ProfileItem live)
        {
            string device = live.DeviceId, session = live.SessionId;
            Action<bool> mute = value => {
                if (live.IsSession) AudioEngine.SetSessionMute(device,session,value);
                else AudioEngine.SetMasterMute(device,value);
            };
            if (target.Muted && !live.Muted) mute(true);
            bool masterChanged = Math.Abs(target.Volume-live.Volume) > 0.0001;
            if (masterChanged)
            {
                if (live.IsSession) AudioEngine.SetSessionVolume(device,session,target.Volume);
                else AudioEngine.SetMasterVolume(device,target.Volume);
            }
            for (int i=0;i<target.Channels.Length;i++)
            {
                // A hardware master write can also move its channel controls.
                if ((live.IsSession || !masterChanged) && Math.Abs(target.Channels[i]-live.Channels[i]) <= 0.0001) continue;
                if (live.IsSession) AudioEngine.SetChannelVolume(device,session,i,target.Channels[i]);
                else AudioEngine.SetDeviceChannelVolume(device,i,target.Channels[i]);
            }
            if (!target.Muted && live.Muted) mute(false);
        }
    }
}
