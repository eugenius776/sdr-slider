# SDR Slider

A small slider on the Windows taskbar for "SDR content brightness", the setting that controls how bright normal content looks while HDR is on.

## Build

Put `SdrSlider.cs` and `build.cmd` in one folder and double-click `build.cmd`. It uses the C# compiler that comes with Windows (.NET Framework 4) and creates `SdrSlider.exe`.

## Use

- Drag or click the slider, or scroll the mouse wheel over it (0 to 100, like in Windows Settings).
- Drag the sun icon to move the slider along the taskbar.
- Right-click for Start with Windows, Reset position, Open HDR settings and Exit.

## Limits

- Not yet tested on a real Windows PC.
- Works only while HDR is on. Otherwise it shows "HDR is off".
- Appears on the main taskbar only. With several HDR monitors, it changes them all together.
- Windows has no public API for changing this setting, so the app uses an undocumented call that a Windows update could break.
