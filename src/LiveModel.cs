using System;
using System.Collections.Generic;
using System.Linq;

namespace SoundDesk
{
    internal static class LiveModel
    {
        internal static string SelectDevice(IEnumerable<string> available, string selected, string defaultId)
        {
            var ids = available.ToList();
            if (selected != null && ids.Contains(selected)) return selected;
            return defaultId != null && ids.Contains(defaultId) ? defaultId : ids.FirstOrDefault();
        }
        internal static string ChannelName(int index, int count)
        {
            if (count == 2) return index == 0 ? L.T("左声道", "Left channel") : L.T("右声道", "Right channel");
            return L.F("声道 {0}", "Channel {0}", index + 1);
        }

        internal static bool Matches(string query, params string[] fields)
        {
            var term = (query ?? "").Trim();
            return term.Length == 0 || fields.Any(field => field != null &&
                field.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0);
        }
    }
}
