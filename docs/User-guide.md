# SoundDesk user guide

## First-run tour

The first time you open SoundDesk, a five-step tour highlights the controls on each page. Use **Next** and **Back** to move through it, then select **Finish**. Choose **Skip** or press `Esc` to leave at any point. After you finish or skip the tour, SoundDesk opens on **Volume mixer** the next time you start it.

| Step | What to try |
| --- | --- |
| 1. Choose a device | Select your speakers, headphones, or microphone. Drag the slider or enter a percentage beside it. |
| 2. Adjust one app | Find the app, then drag its slider, enter a number, or mute it. Expand its name to see associated windows and any individual channels it supports. |
| 3. Find apps by device | On **Devices**, select a device name to expand or collapse its apps. Select **Adjust** at the end of a row to open its volume controls. |
| 4. Track volume changes | On **Volume history**, consecutive adjustments appear as one entry. Turn on detailed logging to capture each change. |
| 5. Choose your preferences | Choose your language and theme. You can also replay the tour from here. |

## 1. Which apps are using a device?

On **Devices**, select a device name to expand or collapse its apps. You can search by device, app, or window name. Matching groups expand as you type. Clear the search to return to the previous layout. Expanding or collapsing all groups affects only the current results. To change a level, select **Adjust** at the end of its row.

## 2. Where should I look when the sound is too quiet?

In **Volume mixer**, select the speakers, headphones, or microphone you want to check. If everything is quiet, check the device volume first, then expand **Channel controls**. If a stereo device supports separate left and right levels, check whether just one side is low. If only one app is quiet, adjust it in the list below. The speaker button toggles mute.

## 3. Why does a player start too quietly every time I open it?

In **Saved volumes**, look up the app or device name to see the volume Windows remembers. Find an editable entry, then quit the app completely, including its notification area icon if it has one. Select **Details**, adjust the values, and select **Save**. SoundDesk backs up the previous settings. You can select **Restore backup** in the same entry if the saved values still match your last edit. For temporary changes while the player is running, check **Volume history**.

## 4. Why do several windows change volume together?

Windows or browser tabs using the same audio session share a volume control. An app can also have several independent controls. Expand the app to see associated window titles. If several processes share the session, hover over its name. The process ID (PID) in the tooltip identifies the process that created the session. You can look it up in Task Manager.

## 5. How do I investigate a volume drop during a call or dictation?

Open SoundDesk before repeating the action that makes the music quieter. In **Volume history**, search for your player or speakers. Look for the time the device, app, or channel level fell and recovered. Select an entry to see the source information Windows provided. A communications event means Windows detected the start or end of call activity. Sometimes Windows reports the event time without reporting how far the music level dropped.

## 6. How do I enter an exact volume?

Type a percentage such as `21` in the box beside the slider. Press `Enter` to apply it or `Esc` to cancel. Speakers and sound cards with fixed volume steps round to the nearest supported value. SoundDesk displays the level that took effect.

## 7. When should I turn on detailed logging?

The **Summary** tab groups a main volume change and the channel changes that follow it into one entry. If the main volume stays the same and Windows reports both stereo channels moving together, the entry shows both channels. Adjusting a single channel produces an entry for just that side. A pause of one second starts a new entry.

For individual readings from each channel, select **Start detailed logging** before reproducing a problem. Select **Stop detailed logging** afterward or **Export all…** to export both histories to CSV. **Clear all…** deletes both sets of local records.

## 8. How do I refresh data or use the keyboard?

On **Volume mixer**, **Saved volumes**, or **Devices**, select **Refresh** or press `F5` to read the data again. All four data pages show their last successful sync time at the lower left. If you see **Partially synced**, hover over it for details. On long lists and the Help page, the arrow beside the scroll bar takes you back to the top.

- Press `Tab` to move between controls.
- With a slider selected, use the arrow keys to adjust its level.
- With a device heading selected on **Devices**, use `←` to collapse the group or `→` to expand it.

## 9. How do I switch languages or themes, or replay the tour?

Open **Settings** at the lower left and choose **English** or **简体中文** under **Display language**. If the interface is in Chinese, open **设置** and select **English** under **显示语言**. You can also choose a light or dark theme on this page. Changes take effect immediately and are remembered the next time you open SoundDesk. To see the five-step tour again, select **Replay tour** in **Settings**.
