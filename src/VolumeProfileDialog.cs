using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SoundDesk
{
    internal sealed class VolumeProfileDialog : Window
    {
        readonly IList<ProfileMatch> matches;
        readonly TextBlock summary, details;
        readonly Button apply, close;
        bool busy;
        public string Outcome { get; private set; }

        internal VolumeProfileDialog(IList<ProfileMatch> matches, IList<string> warnings, string file)
        {
            this.matches=matches;
            Title = L.T("预览声音方案", "Preview volume profile"); FontFamily=new FontFamily("Microsoft YaHei UI, Segoe UI"); FontSize=14;
            WindowStartupLocation=WindowStartupLocation.CenterOwner; ShowInTaskbar=false; Background=Surface.Brush(Surface.Panel);
            Width=Math.Min(820,SystemParameters.WorkArea.Width); Height=Math.Min(555,SystemParameters.WorkArea.Height);
            MinWidth=Math.Min(540,Width); MinHeight=Math.Min(350,Height);
            var body = new DockPanel { Margin=new Thickness(20) };
            var heading = new StackPanel { Margin=new Thickness(0,0,0,14) };
            var fileName = Surface.Text(file,20,Surface.Ink,FontWeights.SemiBold);
            fileName.ToolTip = file; heading.Children.Add(fileName);
            int available=matches.Count(m=>m.Current!=null);
            summary=Surface.Label(L.F("将调整 {0} 项的主音量、声道和静音，跳过 {1} 项。", "Volume, channel and mute settings to restore: {0}. Items to skip: {1}.", available, matches.Count-available),14);
            summary.Margin=new Thickness(0,5,0,0); summary.TextWrapping=TextWrapping.Wrap; heading.Children.Add(summary);
            DockPanel.SetDock(heading,Dock.Top); body.Children.Add(heading);
            var footer = new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right, Margin=new Thickness(0,14,0,0) };
            close=Surface.Button(L.T("取消", "Cancel"),() => Close()); close.IsCancel=true; footer.Children.Add(close);
            apply=Surface.Button(L.T("应用方案", "Apply profile"),Apply); apply.Margin=new Thickness(8,0,0,0); apply.IsEnabled=available>0;
            apply.SetResourceReference(StyleProperty,"PrimaryButton"); footer.Children.Add(apply);
            DockPanel.SetDock(footer,Dock.Bottom); body.Children.Add(footer);
            details=Surface.Label(""); details.TextWrapping=TextWrapping.Wrap;
            var noteArea=new ScrollViewer { Content=details, MaxHeight=94, VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
            DockPanel.SetDock(noteArea,Dock.Bottom); body.Children.Add(noteArea);
            if (warnings.Count>0) details.Text=String.Join("\n",warnings);
            var table = new DataGrid { IsReadOnly=true, AutoGenerateColumns=false, CanUserAddRows=false, CanUserDeleteRows=false,
                CanUserResizeRows=false, ItemsSource=matches };
            TableSurface.Configure(table, false);
            table.Columns.Add(TableSurface.Column(L.T("设备", "Device"), "Device", TableSurface.Star(1.55), 124));
            table.Columns.Add(TableSurface.Column(L.T("设备或应用", "Device or app"), "ObjectName", TableSurface.Star(1.3), 105));
            table.Columns.Add(TableSurface.Column(L.T("主音量", "Volume"), "Target", TableSurface.Star(1.05), 105));
            table.Columns.Add(TableSurface.Column(L.T("声道", "Channels"), "ChannelText", TableSurface.Star(1.3), 130));
            table.Columns.Add(TableSurface.Column(L.T("能否恢复", "Restore status"), "Result", TableSurface.Star(.9), 91));
            body.Children.Add(new BackTop(table, table, null));
            Content=body;
            Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs e) { e.Cancel=busy; };
        }

        async void Apply()
        {
            if (busy || Outcome!=null) return;
            busy=true; close.IsEnabled=apply.IsEnabled=false; summary.Text=L.T("正在核对设备和应用，并恢复方案中的音量…", "Checking devices and apps and restoring their volumes…");
            try
            {
                var report=await Task.Run(()=>VolumeProfiles.Restore(matches,VolumeProfiles.Capture(),VolumeProfiles.Apply));
                summary.Text=Outcome=L.F("已应用 {0} 项，跳过 {1} 项，失败 {2} 项。", "Applied: {0}. Skipped: {1}. Failed: {2}.", report.Applied, report.Skipped, report.Failed);
                details.Text=String.Join("\n",report.Notes);
                close.Content=L.T("关闭", "Close"); apply.Visibility=Visibility.Collapsed;
            }
            catch (Exception e) { summary.Text=L.T("无法读取当前设备，请关闭并重新预览。", "Couldn't read the current devices. Close this window and reopen the preview. ")+e.Message; apply.Visibility=Visibility.Collapsed; }
            finally { busy=false; close.IsEnabled=true; }
        }
    }
}
