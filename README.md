# Cool Token Usage Ring

A Windows 11 tray icon that shows how much of your Claude Code limits you have used. The ring fills up as you use your 5-hour (or weekly) limit, and a popup gives the details.

![The popup, with made-up numbers](docs/popup.png)

The interface is in French only for now.

## Features

- **Ring icon**: green, then orange from 50 %, then red from 80 %. The center spins while Claude Code is working.
- **Popup** on hover or click: 5-hour and weekly limits with their reset times, messages, replies, tokens and tool calls for today, this week or all time, and the last 7 days.
- **Double-click** opens a new Claude Code session in Windows Terminal or PowerShell.
- **6 themes and 4 background styles**, including a port of the Hyprland blur.
- **Optional extras**, all off by default: start with Windows, milliseconds on the taskbar clock, a keyboard language icon, hiding the Windows language indicator.

![The settings page](docs/settings.png)

## Build

You need Windows 11 and Visual Studio or the free [Visual Studio Build Tools](https://visualstudio.microsoft.com/downloads/) (C# compiler).

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
.\CoolTokenUsageRing.exe
```

## What it reads

Everything stays on your computer: the program makes no network request and never opens your Claude login file.

| File | Used for |
| --- | --- |
| `~/.claude/projects/**/*.jsonl` | Token, message and tool call counts |
| `~/.claude/sessions/*.json` | Whether a session is open or working |
| `~/.claude.json` | The limit percentages that Claude Code last saved (`cachedUsageUtilization`) |

It keeps its settings and a cache of the counts in `%APPDATA%\CoolTokenUsageRing`.

The percentages are only as fresh as the last time Claude Code saved them; the popup says how old they are. Run `/usage` in Claude Code to refresh them. When none are saved, the popup shows an estimate instead. These files are internal to Claude Code, so an update may break this.

## Uninstall

Turn off "Démarrer avec Windows" and "Cacher « FRA » de la barre" in the settings if you turned them on, quit from the right-click menu, then delete the program and `%APPDATA%\CoolTokenUsageRing`.

## License

MIT. The Hyprland blur is under the BSD 3-Clause license, see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

This is an independent project. It is not made, endorsed or supported by Anthropic.
