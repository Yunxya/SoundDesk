using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SoundDesk
{
    internal sealed class SyncStatus : TextBlock
    {
        readonly string[] pageNames;
        readonly DateTime?[] lastRead = new DateTime?[4];
        readonly string[] problems = new string[4];
        readonly bool[] partial = new bool[4];
        int page;
        bool compact;

        internal SyncStatus(string[] pageNames)
        {
            this.pageNames = pageNames;
            Height = 18;
            Foreground = Surface.Brush(Surface.Muted);
            AutomationProperties.SetAutomationId(this, "SidebarSyncStatus");
            ShowPage(0, false);
        }

        internal void ShowPage(int selected, bool narrow)
        {
            // Help and settings keep the last data page's status in the same slot.
            if (selected < lastRead.Length) page = selected;
            compact = narrow;
            // The icon buttons have 10 DIP side gutters; the time can also use those gutters.
            Margin = new Thickness(compact ? -8 : 11,8,compact ? -8 : 0,0);
            FontSize = 12;
            TextAlignment = compact ? TextAlignment.Center : TextAlignment.Left;
            UpdateLabel();
        }

        internal void Report(int sourcePage, DateTime? time, string problem)
        {
            if (time.HasValue) lastRead[sourcePage] = time;
            problems[sourcePage] = problem;
            partial[sourcePage] = time.HasValue && problem != null;
            if (sourcePage == page) UpdateLabel();
        }

        void UpdateLabel()
        {
            string time = lastRead[page].HasValue ? lastRead[page].Value.ToString("HH:mm:ss",CultureInfo.InvariantCulture) : null;
            string problem = problems[page];
            string full = partial[page] ? L.T("部分同步  ", "Partially synced  ") + time :
                problem ?? (time == null ? L.T("正在同步…", "Syncing…") : L.T("已同步  ", "Synced  ") + time);
            string description = pageNames[page] + " · " + full;
            if (partial[page]) description += L.F("（{0}）", " ({0})", problem);
            else if (problem != null && time != null) description += L.F("（上次读取 {0}）", " (last read {0})", time);
            Text = !compact ? full : partial[page] ? L.T("部分同步", "Partial") : problem != null ? L.T("未同步", "Offline") : time ?? L.T("同步中", "Syncing");
            ToolTip = description;
            AutomationProperties.SetName(this, description);
        }
        internal void LanguageChanged()
        {
            for (int i = 0; i < problems.Length; i++)
                if (problems[i] != null) problems[i] = L.T("请刷新查看详情", "Refresh for details");
            UpdateLabel();
        }
    }
}
