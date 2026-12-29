# VSnap

Top/bottom window snapping for vertical monitors on Windows 10.

Windows 10 only snaps windows left and right, which is not much use on a vertical screen. VSnap adds the missing halves and a Windows 11 style picker for the other half. It sleeps until you drag a window, so it uses no CPU when idle.

## Use

On a vertical monitor, drag a window to:

| Where | Result |
| --- | --- |
| Left or right side, upper part | Top half |
| Left or right side, lower part | Bottom half |
| Bottom edge | Bottom half |
| Very top | Maximized |

Then click a window in the picker to fill the other half, or press Esc to skip. Horizontal monitors keep the normal Windows snapping.

## Install

1. Click **Code > Download ZIP** and extract it.
2. Double-click `install.cmd`.

It builds the app from `VSnap.cs` using the compiler that comes with Windows, so nothing else is needed. 64-bit Windows 10 only. No administrator rights required.

## Uninstall

Right-click the tray icon, untick **Start with Windows**, choose **Exit**, then delete the `VSnap` folder in your user folder.

## Known limits

- It cannot move apps running as administrator, such as Task Manager.
- A faint 1 px line can show on the neighbouring monitor beside a snapped window. That is the window outline, moved out of the way so snapped windows sit flush.

## License

[MIT](LICENSE)
