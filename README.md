<img src="docs/icon.png" width="96" alt="Red dragon mask on a dark keycap">

# Redragon K552 Control

A small Windows app that remaps keys and controls the lighting on the **Redragon Kumara K552-KB**, the rainbow version with fixed colors, which has no software of its own.

![The Keys page, with Menu + K set to type "hello"](docs/keys.png)

## Download

1. Get the zip from the [latest release](https://github.com/omarabady1/redragon-k552-control/releases/latest) and unzip it into a folder you'll keep.
2. Open **Redragon K552 Control.exe**. There is nothing to install.

The app isn't signed, so Windows may warn you the first time. If you'd rather not run a downloaded program, [build it yourself](#build-it-yourself) in one step.

Made for 64-bit Windows with .NET Framework 4.8, which Windows 11 includes. It has only been tested on Windows 11.

## What it does

**Keys**
- Make a key send another key or shortcut, type text, open an app, file or website, play a macro, or do nothing.
- Make shortcuts from several keys: Ctrl, Shift, Alt and Win, or ordinary keys such as Caps Lock + J or A + S + D.
- Set different rules for different apps.
- Turn remapping on or off with Ctrl + Shift + Alt + F12.

**Lighting**
- Choose one of the 9 built-in effects, and set brightness and speed.

![The Lighting page](docs/lighting.png)

Changes save and apply right away. Closing the window keeps the app running by the clock so your keys keep working. **Exit** quits it, and your keys go back to normal.

## Good to know

- **Fn can't be remapped.** The keyboard handles it internally. Click Fn in the picture to use Menu or Caps Lock as your own Fn instead: hold it for shortcuts, or tap it for its normal job.
- **Letters held for a combo are typed when you let go.** That can get in the way in games, so Menu or Caps Lock are better choices there.
- **Remapping applies to every keyboard on the PC**, including a laptop's own, because Windows doesn't tell the app which one a key came from. By default it only runs while the K552 is plugged in.
- **With other keyboards**, remapping should work if you turn off "Only while Gaming KB is plugged in". Lighting won't.
- **Some programs ignore it.** Apps running as administrator don't see remapped keys unless this one also runs as administrator, and some games block this kind of tool or may not allow macros.
- **Privacy:** the app doesn't use the internet. It only records keys while you're recording a macro or picking a shortcut. Your rules, including any text you set a key to type, are stored unencrypted in `settings.json` next to the app, so don't use it for passwords.

## How the lighting works

The keyboard (USB ID `258A:002A`) keeps its lighting settings in HID feature report 10, which is 42 bytes long. The layout was worked out by watching what the keyboard's own Fn shortcuts change:

| Byte | Meaning | Values seen |
|---|---|---|
| 0 | Report number | 10 |
| 1 | Effect | 1 to 9 |
| 2 | Color group, never changed by the app | 1 |
| 3 | Speed, lower is faster | 0 to 3 |
| 4 | Brightness | 1 to 5 |
| 5 to 41 | Unused | 0 |

Other keyboards use the same USB ID but may expect different commands. So the app first checks the keyboard's built-in key table (report 9), and leaves the lighting alone if it doesn't match. It never writes to any other report. **Don't experiment with report 5**: it belongs to the firmware updater.

`lighting/` has the read-only tool used for this and what it recorded.

## Build it yourself

This uses the C# compiler that comes with Windows, so there is nothing to install:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

To run the tests:

```powershell
powershell -ExecutionPolicy Bypass -File tests\run.ps1
```

## License

[MIT](LICENSE)

---

This is an unofficial project. It isn't made or endorsed by Redragon, and the dragon icon is an original drawing, not Redragon's logo.
