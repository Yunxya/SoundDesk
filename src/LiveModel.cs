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
        internal static bool Matches(string query, params string[] fields)
        {
            var term = (query ?? "").Trim();
            return term.Length == 0 || fields.Any(field => field != null &&
                field.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0);
        }
    }
}
