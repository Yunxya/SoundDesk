using System.Globalization;

namespace SoundDesk
{
    internal static class L
    {
        static volatile bool english;
        internal static bool English { get { return english; } }
        internal static void UseEnglish(bool value) { english = value; }
        internal static string T(string chinese, string englishText) { return english ? englishText : chinese; }
        internal static string F(string chinese, string englishText, params object[] values)
        {
            return string.Format(CultureInfo.CurrentCulture, T(chinese, englishText), values);
        }
    }
}
