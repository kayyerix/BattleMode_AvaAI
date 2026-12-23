# BattleMode

Open source, made by **kayyerix**. MIT license.

A Windows tray assistant with a voice companion called **Ava**: intro sequence, music player, three widgets
(agenda, clock and weather, chat), spoken reminders, screen and file help, BINUSMAYA schedule sync.

## Install
1. Download `Setup.exe` from **Releases**.
2. For Ava's voice install Python, then run `py -m pip install edge-tts`.
3. Press Win+R, run `notepad "%APPDATA%\BattleModeData\battlemode.env"` and fill it in (see `battlemode.env.example`).
4. Put your intro song at `Music\intro.mp3`, or choose another in Settings.

Shortcuts: see `shortcut.txt`. Build from source: Actions > "Build Setup.exe", or `dotnet publish -c Release` with .NET 10.

## Privacy
Your questions and voice go to Groq. When you ask about the screen or a file, the screenshot or file text goes to Groq too.
Spoken text goes to Microsoft's online voice service through edge-tts. Weather uses Open-Meteo. Keys stay on your PC.

## Disclaimer
Personal project. Not affiliated with BINUS University or Microsoft. BINUSMAYA sync uses an unofficial, read-only API
that can change at any time; use it with your own account and at your own risk.

## License
[MIT](LICENSE) © 2026 kayyerix
