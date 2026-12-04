using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace SoundDesk
{
    // Windows signals one event for writes/creates/deletes in this user's audio store.
    // Re-arm before requesting a read so changes during enumeration trigger another read.
    internal sealed class SavedStoreWatcher : IDisposable
    {
        readonly string path;
        readonly Action changed;
        readonly Action<Exception> failed;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly AutoResetEvent signal = new AutoResetEvent(false);
        readonly Thread worker;
        RegistryKey key;
        int stopped;

        internal SavedStoreWatcher(string path, Action changed, Action<Exception> failed)
        {
            this.path = path; this.changed = changed; this.failed = failed;
            try
            {
                key = Arm();
                worker = new Thread(Wait) { IsBackground = true, Name = "SoundDesk saved audio notifications" };
                worker.Start();
            }
            catch
            {
                if (key != null) key.Dispose();
                signal.Dispose(); stop.Dispose();
                throw;
            }
        }

        RegistryKey Arm()
        {
            string candidate = path;
            while (candidate.Length != 0)
            {
                var next = Registry.CurrentUser.OpenSubKey(candidate);
                if (next != null)
                {
                    bool target = String.Equals(candidate, path, StringComparison.OrdinalIgnoreCase);
                    const uint names = 1, values = 4, threadAgnostic = 0x10000000;
                    int error = RegNotifyChangeKeyValue(next.Handle, target, threadAgnostic | names | (target ? values : 0),
                        signal.SafeWaitHandle, true);
                    if (error == 0)
                    {
                        // A missing descendant might have appeared between the failed
                        // target open and this registration. Recheck the immediate child.
                        if (!target)
                        {
                            string rest = path.Substring(candidate.Length + 1);
                            int separator = rest.IndexOf('\\');
                            string child = separator < 0 ? rest : rest.Substring(0, separator);
                            using (var appeared = next.OpenSubKey(child)) { if (appeared != null) signal.Set(); }
                        }
                        return next;
                    }
                    next.Dispose();
                    if (error != 1018) throw new Win32Exception(error); // Deleted between OpenSubKey and registration.
                }
                int split = candidate.LastIndexOf('\\');
                if (split < 0) break;
                candidate = candidate.Substring(0,split);
            }
            throw new IOException(L.T("暂时无法自动跟踪 Windows 保存的音量。", "Could not watch for changes to volumes saved by Windows."));
        }

        void Wait()
        {
            var handles = new WaitHandle[] { stop, signal };
            try
            {
                while (WaitHandle.WaitAny(handles) == 1)
                {
                    key.Dispose(); key = null;
                    key = Arm();
                    changed();
                }
            }
            catch (Exception ex) { if (!stop.WaitOne(0)) failed(ex); }
            finally { if (key != null) key.Dispose(); }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref stopped, 1) != 0) return;
            stop.Set(); worker.Join(); signal.Dispose(); stop.Dispose();
        }

        [DllImport("advapi32.dll")]
        static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, [MarshalAs(UnmanagedType.Bool)] bool subtree,
            uint filter, SafeWaitHandle signal, [MarshalAs(UnmanagedType.Bool)] bool async);
    }
}
