using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace SoundDesk
{
    internal static class WindowCatalog
    {
        // Query only top-level captions owned by the session processes. A caption does not
        // identify which window originated an audio stream inside a process.
        internal static Dictionary<int, string[]> Read(IEnumerable<int> processIds)
        {
            var titles = processIds.Where(id => id > 0).Distinct().ToDictionary(id => id, id => new List<string>());
            int self;
            using (var process = Process.GetCurrentProcess()) self = process.Id;
            if (titles.Keys.Any(id => id != self))
            {
                EnumWindows(delegate(IntPtr hwnd, IntPtr ignored)
                {
                    int owner;
                    GetWindowThreadProcessId(hwnd, out owner);
                    List<string> matching;
                    // GetWindowText can synchronously send WM_GETTEXT to windows in this process.
                    if (owner == self || !titles.TryGetValue(owner, out matching) || !IsWindowVisible(hwnd)) return true;
                    int cloaked;
                    const int DwmCloaked = 14;
                    if (DwmGetWindowAttribute(hwnd, DwmCloaked, out cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
                    int length = GetWindowTextLengthW(hwnd);
                    if (length <= 0) return true;
                    var buffer = new StringBuilder(Math.Min(length, 32767) + 1);
                    if (GetWindowTextW(hwnd, buffer, buffer.Capacity) > 0)
                    {
                        string title = buffer.ToString().Trim();
                        if (title.Length > 0) matching.Add(title);
                    }
                    return true;
                }, IntPtr.Zero);
            }
            return titles.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
        }

        private delegate bool WindowCallback(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr window, out int processId);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll", ExactSpelling = true)] private static extern int GetWindowTextLengthW(IntPtr window);
        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextW(IntPtr window, StringBuilder caption, int capacity);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    }
}
