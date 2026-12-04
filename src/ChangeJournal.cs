using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Target = System.Tuple<string, bool, string, int, string>;

namespace SoundDesk
{
    internal sealed class ChangeJournal : IDisposable
    {
        public const int Limit = 2000, DetailLimit = 10000, QuietMilliseconds = 1000;
        const int BatchMilliseconds = 250;
        const long Never = Int64.MaxValue;

        sealed class Log
        {
            public readonly string Table;
            public readonly int Capacity;
            public readonly LinkedList<AudioChange> Rows = new LinkedList<AudioChange>();
            public readonly Dictionary<long, AudioChange> Dirty = new Dictionary<long, AudioChange>();
            public long Sequence;
            public Log(string table, int capacity) { Table = table; Capacity = capacity; }
        }
        sealed class Movement
        {
            public LinkedListNode<AudioChange> Node;
            public long Due;
            public HashSet<Target> Components;
            public Tuple<double,double> StereoEnd;
        }

        readonly object gate = new object();
        readonly string file;
        readonly Log summaries = new Log("changes", Limit), details = new Log("details", DetailLimit);
        readonly Dictionary<Target, Movement> active = new Dictionary<Target, Movement>();
        // A group owns the physical controls whose readings were folded into it.
        // An independent edit of any of these controls ends that group immediately.
        readonly Dictionary<Target, Target> componentOwner = new Dictionary<Target, Target>();
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly Timer timer;
        long batchDue = Never, scheduled = Never;
        IntPtr db;
        bool detailed, disposed, databaseUnavailable;
        string error;

        public string Error { get { lock (gate) return error; } }
        internal bool DetailedEnabled { get { lock (gate) return detailed; } }
        internal bool HasEntries { get { lock (gate) return summaries.Rows.Count + details.Rows.Count != 0; } }

        public ChangeJournal(string folder)
        {
            file = Path.Combine(folder, "history.db");
            timer = new Timer(OnTimer, null, Timeout.Infinite, Timeout.Infinite);
            if (!File.Exists(file)) return;
            try { Open(); Load(summaries); Load(details); }
            catch (Exception ex) { DisableStorage(ex); }
        }

        internal void SetDetailed(bool enabled)
        {
            lock (gate) { CheckOpen(); detailed = enabled; }
        }
        internal List<AudioChange> Read(bool detailed = false)
        {
            lock (gate) return (detailed ? details : summaries).Rows.Reverse().ToList();
        }
        internal void ReadBoth(out List<AudioChange> summaryRows, out List<AudioChange> detailRows)
        {
            lock (gate)
            {
                summaryRows = summaries.Rows.Reverse().ToList();
                detailRows = details.Rows.Reverse().ToList();
            }
        }

        static Target Key(AudioChange item)
        {
            return Tuple.Create(item.DeviceId ?? "", item.IsCapture, item.SessionId ?? "", item.ProcessId, item.Field ?? "");
        }
        static double? Percentage(string text)
        {
            double value;
            if (String.IsNullOrEmpty(text) || !text.EndsWith("%", StringComparison.Ordinal)) return null;
            return Double.TryParse(text.Substring(0,text.Length-1), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && value >= 0 && value <= 100 ? (double?)value : null;
        }
        static AudioChange Snapshot(AudioChange input)
        {
            var item = input.Copy();
            item.EndTime = item.Time; item.Count = 1;
            var a = item.BeforeLevel ?? Percentage(item.Before);
            var b = item.AfterLevel ?? Percentage(item.After);
            item.BeforeLevel = item.BeforeLevel ?? a;
            item.AfterLevel = item.AfterLevel ?? b;
            if (a.HasValue && b.HasValue)
            {
                item.Minimum = Math.Min(a.Value, b.Value);
                item.Maximum = Math.Max(a.Value, b.Value);
            }
            else { item.Minimum = null; item.Maximum = null; }
            return item;
        }
        static Tuple<double,double> StereoLevels(AudioChange item, bool before)
        {
            var readings = item.DetailChanges;
            if (item.Field != "左右声道" || readings == null || readings.Length != 2) return null;
            var left = readings[0];
            var right = readings[1];
            double? l = before ? left.BeforeLevel ?? Percentage(left.Before) : left.AfterLevel ?? Percentage(left.After);
            double? r = before ? right.BeforeLevel ?? Percentage(right.Before) : right.AfterLevel ?? Percentage(right.After);
            return l.HasValue && r.HasValue ? Tuple.Create(l.Value,r.Value) : null;
        }
        static bool Continues(AudioChange previous, AudioChange next)
        {
            var gap = next.Time - previous.EndTime;
            return next.Minimum.HasValue && previous.Context == next.Context && previous.Source == next.Source &&
                gap >= TimeSpan.Zero && gap.TotalMilliseconds < QuietMilliseconds && previous.AfterLevel == next.BeforeLevel;
        }
        static AudioChange Extend(AudioChange previous, AudioChange item)
        {
            // Replace the snapshot so a simultaneous export keeps a coherent version.
            var update = previous.Copy();
            update.After = item.After; update.AfterLevel = item.AfterLevel; update.EndTime = item.Time;
            update.Count++; update.Minimum = Math.Min(previous.Minimum.Value,item.Minimum.Value);
            update.Maximum = Math.Max(previous.Maximum.Value,item.Maximum.Value);
            return update;
        }

        internal void Add(AudioChange input)
        {
            if (input == null) throw new ArgumentNullException("input");
            lock (gate)
            {
                CheckOpen();
                var item = Snapshot(input);
                long now = clock.ElapsedMilliseconds;
                var key = Key(item);
                var components = input.DetailChanges;
                var stereoBefore = StereoLevels(input,true);
                var stereoAfter = StereoLevels(input,false);
                if (stereoBefore != null && stereoAfter != null)
                {
                    item.Minimum = Math.Min(Math.Min(stereoBefore.Item1,stereoBefore.Item2), Math.Min(stereoAfter.Item1,stereoAfter.Item2));
                    item.Maximum = Math.Max(Math.Max(stereoBefore.Item1,stereoBefore.Item2), Math.Max(stereoAfter.Item1,stereoAfter.Item2));
                }
                CheckOverlap(key, key, now);
                if (components == null)
                {
                    if (detailed) AddDetail(item.Copy(), now);
                }
                else foreach (var raw in components)
                {
                    CheckOverlap(Key(raw), key, now);
                    if (detailed) AddDetail(Snapshot(raw), now);
                }
                Movement movement;
                if (active.TryGetValue(key, out movement))
                {
                    var previous = movement.Node.Value;
                    if (now < movement.Due && Equals(movement.StereoEnd,stereoBefore) && Continues(previous,item))
                    {
                        movement.Node.Value = Extend(previous,item);
                        movement.Due = now + QuietMilliseconds;
                        movement.StereoEnd = stereoAfter;
                        TrackComponents(movement, key, components);
                        Schedule(now);
                        return;
                    }
                    Stage(summaries, previous, now);
                    Forget(key, movement);
                }
                var node = Append(summaries, item);
                if (item.Minimum.HasValue)
                {
                    active[key] = movement = new Movement { Node = node, Due = now + QuietMilliseconds, StereoEnd = stereoAfter };
                    TrackComponents(movement, key, components);
                }
                else Stage(summaries,item,now);
                Schedule(now);
            }
        }

        void AddDetail(AudioChange item, long now)
        {
            Append(details, item);
            Stage(details, item, now);
        }
        void CheckOverlap(Target field, Target next, long now)
        {
            Target prior;
            if (!componentOwner.TryGetValue(field, out prior)) prior = field;
            if (prior.Equals(next)) return;
            Movement movement;
            if (!active.TryGetValue(prior, out movement)) return;
            Stage(summaries, movement.Node.Value, now);
            Forget(prior, movement);
        }
        void TrackComponents(Movement movement, Target owner, AudioChange[] changes)
        {
            if (changes == null) return;
            foreach (var change in changes)
            {
                var field = Key(change);
                if (field.Equals(owner)) continue;
                if (movement.Components == null) movement.Components = new HashSet<Target>();
                if (movement.Components.Add(field)) componentOwner[field] = owner;
            }
        }
        void Forget(Target key, Movement movement)
        {
            active.Remove(key);
            if (movement.Components != null)
                foreach (var field in movement.Components) componentOwner.Remove(field);
        }

        LinkedListNode<AudioChange> Append(Log log, AudioChange item)
        {
            item.EntryId = ++log.Sequence;
            var node = log.Rows.AddLast(item);
            if (log.Rows.Count <= log.Capacity) return node;
            var oldest = log.Rows.First;
            if (log == summaries)
            {
                var key = Key(oldest.Value);
                Movement movement;
                if (active.TryGetValue(key,out movement) && movement.Node == oldest) Forget(key, movement);
            }
            log.Dirty.Remove(oldest.Value.EntryId);
            log.Rows.RemoveFirst();
            return node;
        }
        void Stage(Log log, AudioChange item, long now)
        {
            log.Dirty[item.EntryId] = item;
            if (batchDue == Never) batchDue = now + BatchMilliseconds;
        }
        void Schedule(long now)
        {
            long due = batchDue;
            foreach (var movement in active.Values) due = Math.Min(due,movement.Due);
            if (due >= scheduled) return;
            scheduled = due;
            timer.Change((int)Math.Max(0,due-now), Timeout.Infinite);
        }
        void OnTimer(object unused)
        {
            lock (gate)
            {
                if (disposed) return;
                scheduled = Never;
                long now = clock.ElapsedMilliseconds;
                foreach (var key in active.Where(p => p.Value.Due <= now).Select(p => p.Key).ToList())
                {
                    Stage(summaries,active[key].Node.Value,now);
                    Forget(key, active[key]);
                    batchDue = now;
                }
                if (batchDue <= now) Commit();
                Schedule(now);
            }
        }
        void Commit()
        {
            batchDue = Never;
            if (databaseUnavailable || (summaries.Dirty.Count == 0 && details.Dirty.Count == 0)) return;
            try
            {
                Open();
                Execute("BEGIN IMMEDIATE");
                try { Save(summaries); Save(details); Execute("COMMIT"); }
                catch { Execute("ROLLBACK"); throw; }
                summaries.Dirty.Clear(); details.Dirty.Clear();
            }
            catch (Exception ex) { DisableStorage(ex); }
        }
        void DisableStorage(Exception ex)
        {
            error = ex.Message;
            databaseUnavailable = true;
            CloseDatabase();
        }
        void CheckOpen()
        {
            if (disposed) throw new ObjectDisposedException("ChangeJournal");
        }
        internal void Clear()
        {
            lock (gate)
            {
                CheckOpen();
                CloseDatabase();
                try { File.Delete(file); }
                catch (DirectoryNotFoundException) { /* The journal has never been written. */ }
                catch (Exception ex) { error = ex.Message; throw new IOException(L.T("无法删除历史文件。", "Couldn’t delete the history file. ") + ex.Message, ex); }
                summaries.Rows.Clear(); details.Rows.Clear();
                summaries.Dirty.Clear(); details.Dirty.Clear(); active.Clear(); componentOwner.Clear();
                scheduled = batchDue = Never;
                timer.Change(Timeout.Infinite,Timeout.Infinite);
                try
                {
                    foreach (string suffix in new[] {"-journal","-wal","-shm"})
                        if (File.Exists(file + suffix)) File.Delete(file + suffix);
                    databaseUnavailable = false; error = null;
                }
                catch (Exception ex)
                {
                    DisableStorage(ex); throw new IOException(L.T("历史库已清空，辅助文件删除失败。", "History was cleared, but the supporting files could not be deleted. ") + ex.Message,ex);
                }
            }
        }
        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                timer.Dispose();
                foreach (var movement in active.Values) summaries.Dirty[movement.Node.Value.EntryId] = movement.Node.Value;
                active.Clear(); componentOwner.Clear();
                Commit(); CloseDatabase();
                disposed = true;
            }
        }
        void CloseDatabase()
        {
            if (db == IntPtr.Zero) return;
            sqlite3_close(db); db = IntPtr.Zero;
        }

        const string BasicColumns = "id INTEGER PRIMARY KEY,time TEXT NOT NULL,deviceId TEXT,device TEXT,session TEXT,app TEXT,pid INTEGER,field TEXT,previous TEXT,value TEXT,source TEXT,capture INTEGER";
        const string NewColumns = "endTime TEXT,samples INTEGER,low REAL,high REAL,context TEXT,rawBefore REAL,rawAfter REAL,generatedLabels INTEGER";
        const string Fields = "id,time,deviceId,device,session,app,pid,field,previous,value,source,capture,endTime,samples,low,high,context,rawBefore,rawAfter,generatedLabels";
        void Open()
        {
            if (db != IntPtr.Zero) return;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            Check(sqlite3_open_v2(Utf8(file),out db,2 | 4 | 0x10000,IntPtr.Zero));
            Check(sqlite3_busy_timeout(db,2500));
            Execute("BEGIN IMMEDIATE");
            try
            {
                var columns = EnsureColumns("changes");
                EnsureColumns("details");
                // Groups may settle in a different order from when they started. Prune once
                // per committed batch by the oldest retained ID in each independent log.
                Execute("DROP TRIGGER IF EXISTS trim_history");
                if (!columns.Contains("samples")) MigrateLegacy();
                Execute("COMMIT");
            }
            catch { Execute("ROLLBACK"); throw; }
        }
        HashSet<string> EnsureColumns(string table)
        {
            Execute("CREATE TABLE IF NOT EXISTS " + table + " (" + BasicColumns + "," + NewColumns + ")");
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var info = Prepare("PRAGMA table_info(" + table + ")");
            try { int rc; while ((rc = sqlite3_step(info)) == 100) columns.Add(Column(info,1)); if (rc != 101) Check(rc); }
            finally { sqlite3_finalize(info); }
            foreach (var definition in NewColumns.Split(','))
                if (!columns.Contains(definition.Split(' ')[0])) Execute("ALTER TABLE " + table + " ADD COLUMN " + definition);
            return columns;
        }
        void MigrateLegacy()
        {
            // The v1.1 table holds at most 2,000 notifications. Keep the originals
            // separately and replay their recorded timestamps using the live grouping rules.
            var old = new Log("changes",Limit);
            Load(old);
            var merged = new Log("changes",Limit);
            var raw = new Log("details",DetailLimit);
            var openGroups = new Dictionary<Target,LinkedListNode<AudioChange>>();
            foreach (var original in old.Rows)
            {
                var item = Snapshot(original);
                raw.Rows.AddLast(item); raw.Dirty.Add(item.EntryId,item);
                var key = Key(item);
                LinkedListNode<AudioChange> prior;
                if (openGroups.TryGetValue(key,out prior) && Continues(prior.Value,item))
                    prior.Value = Extend(prior.Value,item);
                else
                {
                    var node = merged.Rows.AddLast(item);
                    if (item.Minimum.HasValue) openGroups[key] = node;
                    else openGroups.Remove(key);
                }
            }
            foreach (var item in merged.Rows) merged.Dirty.Add(item.EntryId,item);
            Execute("DELETE FROM changes");
            Save(merged); Save(raw);
        }
        void Load(Log log)
        {
            var query = Prepare("SELECT " + Fields + " FROM (SELECT * FROM " + log.Table +
                " ORDER BY id DESC LIMIT " + log.Capacity + ") ORDER BY id");
            try
            {
                int rc;
                while ((rc = sqlite3_step(query)) == 100)
                {
                    long id = sqlite3_column_int64(query,0); log.Sequence = id;
                    var time = DateTimeOffset.ParseExact(Column(query,1),"o",CultureInfo.InvariantCulture);
                    DateTimeOffset end;
                    if (!DateTimeOffset.TryParseExact(Column(query,12),"o",CultureInfo.InvariantCulture,DateTimeStyles.None,out end)) end = time;
                    Guid context; Guid.TryParse(Column(query,16),out context);
                    var item = new AudioChange { EntryId=id,Time=time,EndTime=end,DeviceId=Column(query,2),DeviceName=Column(query,3),
                        SessionId=Column(query,4),Application=Column(query,5),ProcessId=sqlite3_column_int(query,6),Field=Column(query,7),
                        Before=Column(query,8),After=Column(query,9),Source=ReadSource(query),IsCapture=sqlite3_column_int(query,11)!=0,
                        Count=Math.Max(1,sqlite3_column_int(query,13)),Minimum=Number(query,14),Maximum=Number(query,15),Context=context,
                        BeforeLevel=Number(query,17),AfterLevel=Number(query,18),Labels=(AudioChange.GeneratedLabel)sqlite3_column_int(query,19) };
                    if (!item.Minimum.HasValue && item.Count == 1)
                    {
                        var before = Percentage(item.Before); var after = Percentage(item.After);
                        if (before.HasValue && after.HasValue)
                        {
                            item.Minimum = Math.Min(before.Value,after.Value); item.Maximum = Math.Max(before.Value,after.Value);
                        }
                    }
                    log.Rows.AddLast(item);
                }
                if (rc != 101) Check(rc);
            }
            finally { sqlite3_finalize(query); }
        }
        void Save(Log log)
        {
            if (log.Dirty.Count == 0) return;
            var stmt = Prepare("INSERT INTO " + log.Table + " (" + Fields + ") VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)");
            try
            {
                foreach (var e in log.Dirty.Values)
                {
                    Check(sqlite3_bind_int64(stmt,1,e.EntryId)); Bind(stmt,2,e.Time.ToString("o",CultureInfo.InvariantCulture));
                    Bind(stmt,3,e.DeviceId); Bind(stmt,4,e.DeviceName); Bind(stmt,5,e.SessionId); Bind(stmt,6,e.Application);
                    Check(sqlite3_bind_int(stmt,7,e.ProcessId)); Bind(stmt,8,e.Field); Bind(stmt,9,e.Before); Bind(stmt,10,e.After);
                    Bind(stmt,11,e.Source); Check(sqlite3_bind_int(stmt,12,e.IsCapture ? 1 : 0));
                    Bind(stmt,13,e.EndTime.ToString("o",CultureInfo.InvariantCulture)); Check(sqlite3_bind_int(stmt,14,e.Count));
                    Bind(stmt,15,e.Minimum); Bind(stmt,16,e.Maximum);
                    Bind(stmt,17,e.Context == Guid.Empty ? "" : e.Context.ToString("D"));
                    Bind(stmt,18,e.BeforeLevel); Bind(stmt,19,e.AfterLevel); Check(sqlite3_bind_int(stmt,20,(int)e.Labels));
                    int rc = sqlite3_step(stmt); if (rc != 101) Check(rc);
                    Check(sqlite3_reset(stmt));
                }
            }
            finally { sqlite3_finalize(stmt); }
            Execute("DELETE FROM " + log.Table + " WHERE id < " + log.Rows.First.Value.EntryId.ToString(CultureInfo.InvariantCulture));
        }
        void Check(int code)
        {
            if (code != 0) throw new IOException(db == IntPtr.Zero ? L.T("无法打开本地记录库。", "Couldn’t open the local history database.") : ReadUtf8(sqlite3_errmsg(db)));
        }
        IntPtr Prepare(string sql)
        {
            IntPtr stmt;
            Check(sqlite3_prepare_v2(db, Utf8(sql), -1, out stmt, IntPtr.Zero));
            return stmt;
        }
        void Execute(string sql)
        {
            var stmt = Prepare(sql);
            try { int rc = sqlite3_step(stmt); if (rc != 101) Check(rc); }
            finally { sqlite3_finalize(stmt); }
        }
        void Bind(IntPtr stmt, int index, string text)
        {
            var encoded = Utf8(text ?? "");
            Check(sqlite3_bind_text(stmt,index,encoded,encoded.Length-1,new IntPtr(-1)));
        }
        void Bind(IntPtr stmt,int index,double? value)
        {
            Check(value.HasValue ? sqlite3_bind_double(stmt,index,value.Value) : sqlite3_bind_null(stmt,index));
        }
        static double? Number(IntPtr stmt,int i) { return sqlite3_column_type(stmt,i) == 5 ? (double?)null : sqlite3_column_double(stmt,i); }
        static byte[] Utf8(string text) { return Encoding.UTF8.GetBytes(text + "\0"); }
        static string ReadUtf8(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return "";
            int len = 0; while (Marshal.ReadByte(ptr,len) != 0) len++;
            var bytes = new byte[len]; Marshal.Copy(ptr, bytes, 0, len); return Encoding.UTF8.GetString(bytes);
        }
        static string ReadSource(IntPtr query)
        {
            var source = Column(query,10);
            return source == "声台" ? "SoundDesk" : source;
        }
        static string Column(IntPtr s, int i) { return ReadUtf8(sqlite3_column_text(s,i)); }
        const string Lib = "winsqlite3.dll";
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern int sqlite3_open_v2(byte[] name,out IntPtr db,int flags,IntPtr vfs);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern int sqlite3_close(IntPtr db);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern int sqlite3_busy_timeout(IntPtr db,int ms);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern IntPtr sqlite3_errmsg(IntPtr db);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern int sqlite3_prepare_v2(IntPtr db,byte[] sql,int size,out IntPtr statement,IntPtr tail);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern int sqlite3_step(IntPtr stmt);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern int sqlite3_reset(IntPtr stmt);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern int sqlite3_finalize(IntPtr stmt);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern int sqlite3_bind_text(IntPtr stmt,int i,byte[] text,int length,IntPtr destructor);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern int sqlite3_bind_int(IntPtr stmt,int i,int value);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern int sqlite3_bind_int64(IntPtr stmt,int i,long value);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern int sqlite3_bind_double(IntPtr stmt,int i,double value);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern int sqlite3_bind_null(IntPtr stmt,int i);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern IntPtr sqlite3_column_text(IntPtr stmt,int i);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern int sqlite3_column_int(IntPtr stmt,int i);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern long sqlite3_column_int64(IntPtr stmt,int i);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern int sqlite3_column_type(IntPtr stmt,int i);
        [DllImport(Lib, CallingConvention=CallingConvention.StdCall)] static extern double sqlite3_column_double(IntPtr stmt,int i);
    }
}
