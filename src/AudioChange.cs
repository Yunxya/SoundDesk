using System;

namespace SoundDesk
{
    internal sealed class AudioChange
    {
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

        internal AudioChange Copy()
        {
            var snapshot = (AudioChange)MemberwiseClone();
            snapshot.DetailChanges = null;
            return snapshot;
        }
    }
}
