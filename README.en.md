# SoundDesk

[简体中文](README.md) · English

SoundDesk records volume changes for Windows devices, channels, and apps. If music suddenly gets quieter when you use your microphone, you can look up which levels dropped and when. You can also change the volume Windows remembers for an app after it closes.

**[Download the portable Windows app (v1.8.0)](https://github.com/Yunxya/SoundDesk/releases/download/v1.8.0/SoundDesk-1.8.0-Windows.zip)** · [Release notes](https://github.com/Yunxya/SoundDesk/releases/tag/v1.8.0)

SoundDesk runs on Windows 10 version 1607 or later and Windows 11 with [.NET Framework 4.8](https://dotnet.microsoft.com/download/dotnet-framework/net48) or later. Extract the ZIP and open `SoundDesk.exe`. You can run it without installing it or signing in as an administrator.

## SoundDesk and Windows sound settings

| What you want to do | Windows sound settings | SoundDesk |
| --- | --- | --- |
| Find out which volume just dropped | The volume mixer shows current levels | Look up the time, device or app, and levels before and after a change. Export the history as a CSV. |
| Change how loud a player will be next time it opens | Adjust the player while it is running | Close the player, then edit its saved volume for a particular device. SoundDesk backs up the previous values. |
| Check speaker balance | Balance controls are in device properties when the driver provides them | Compare the device volume and the level reported for each channel on one screen. |
| Restore a familiar set of levels | Adjust each device and app individually | Load a profile and review which settings can be restored before applying it. |

## Volume history

If music gets quieter when you turn on your microphone, open SoundDesk before you try it again. Once the sound returns to normal, search for the player or speakers in **Volume history** to see when the levels dropped and recovered.

![Detailed history showing volume changes for a music player and both desktop speaker channels](docs/media/en/sounddesk-hero-overview.png)

In this example, the music player dropped from 100% to 21%, and both speaker channels dropped from 100% to 12.59%. Windows reported the changes but did not identify what caused them. The nearby communications event tells you that a call was active at the time.

- **Summary** groups consecutive changes to the same volume control. It keeps the starting, ending, lowest, and highest values, and the number of changes. A pause of one second starts a new entry. SoundDesk keeps up to 2,000 entries.
- **Details** keeps up to 10,000 individual volume, channel, and mute changes reported by Windows. Select **Start detailed logging** before reproducing a problem, then **Stop detailed logging** afterward.
- **Export all…** saves both histories together as a UTF-8 CSV. **Clear all…** deletes the local history files. Previously exported CSV files are kept.

![Starting detailed logging, watching the music volume drop and recover, and stopping the log](docs/media/en/volume-history-diagnostic.gif)

## Saved volumes

If your player sounds fine on headphones but starts too quietly on speakers, search for it in **Saved volumes** and compare its settings for the two devices.

1. Quit the player completely. If it stays in the notification area, quit it there too.
2. Refresh the list and select **Details** for the speaker entry. For editable stereo entries, you can change the main volume, each channel, and the mute setting.
3. Save your changes and reopen the player to check the result. To undo an edit, quit the player again and select **Restore backup** in the same entry. SoundDesk allows a restore when the current values still match its last edit.

![A music player with a saved volume of 12% on the desktop speakers, alongside its editing and restore controls](docs/media/en/saved-default-volume.png)

## Devices, channels, and profiles

In **Volume mixer**, select your speakers, headphones, or microphone. Expand **Channel controls** to see which channels the driver exposes. To set a volume to 21%, type `21` beside the slider and press `Enter`. Use the app list below to adjust one app or expand its name to see the windows that share its volume.

In **Devices**, search for an app to find out which device it uses. Choose **Save profile…** to store the available device and app volumes, channel levels, and mute settings in an XML file. When you select **Load profile…**, SoundDesk shows which items can be restored. A device you have unplugged will be skipped.

![Previewing which devices and apps can be restored before applying a sound profile](docs/media/en/device-overview-profile-restore.gif)

## Frequently asked questions

**Why does the level change to a value like 94.12% after I enter a number?** Some speakers and sound cards support only fixed volume steps. The device rounds to the nearest step, and SoundDesk shows the value Windows reads back.

**Why does changing one browser window affect another?** Windows controls app volume by audio session. Windows or tabs that share a session share its volume.

**Does SoundDesk need to stay open?** You can open it just long enough to check or change a setting. To capture an intermittent drop, leave SoundDesk running before the drop occurs. Recording continues when you switch pages.

To switch between English and Simplified Chinese, open **Settings** and choose a **Display language**. SoundDesk remembers your choice. The [user guide](docs/User-guide.md) covers keyboard shortcuts, themes, and the guided tour.

## Privacy

SoundDesk processes volume events on your computer. It works offline and does not record playback or microphone audio. Exported CSV files and profiles can include device names, app names, or program paths. Review them before sharing.

## Build from source

From the root of this repository, run these commands in Windows PowerShell.

```powershell
.\build.ps1
.\dist\SoundDesk.exe
```

## Credits and license

SoundDesk draws on Nir Sofer’s work on saved app volumes and device controls in [AppAudioConfig](https://www.nirsoft.net/utils/app_audio_config.html) and [SoundVolumeView](https://www.nirsoft.net/utils/sound_volume_view.html). It is available under the [MIT License](LICENSE).
