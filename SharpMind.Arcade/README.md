# SharpMind Arcade

A small Windows desktop shell for the free retro games published by **SharpMind
Entertainment**. It is the companion to the web showcase at
<https://integral2u.github.io/SharpMindEntertainment/> and is intended for the
Microsoft Store as a publicity app for SharpMind Studio.

## What it does

- Opens the live showcase and shows only the **Select your cabinet** section. The
  website stays the single source of truth for the game catalogue and the games
  themselves; there is no separate game list to keep in sync.
- Keeps a permanent header with:
  - **‹ Cabinets** — back to the cabinet selection from any game.
  - **Controls** — controller-to-key mapping.
  - **♥ Support** — opens <https://github.com/sponsors/Integral2u>.
  - **Open on web ↗** — opens the current page or game in the default browser.
- Plays each game in a WebView2 with the usual keyboard controls.
- Maps an Xbox controller to the games' keys through XInput:
  - D-pad / left stick: arrow keys.
  - A: Space, B: Enter, X: R (replay), Y: P (pause), Start: Enter, Back: P.
  - Remap A/B/X/Y/Start/Back to Space, Enter, P, R, Esc or None from **Controls**.
  - The mapping is saved to `%LOCALAPPDATA%\SharpMind\Arcade\controls.json`.
- Shows a retry card if the arcade cannot be reached. It needs an internet
  connection the first time a page or game is loaded.

## Run locally

```powershell
dotnet run --project SharpMind.Arcade
```

Point it at a local copy of the showcase (for example `py -m http.server 5123`
in the company repository) with:

```powershell
dotnet run --project SharpMind.Arcade -- --url=http://127.0.0.1:5123/
```

`SHARPMIND_ARCADE_URL` does the same thing. The default is the live GitHub Pages
site. The app uses a WebView2 user-data folder under
`%LOCALAPPDATA%\SharpMind\Arcade\WebView2`.

## Microsoft Store package

`scripts\build-arcade-msix.ps1` publishes the WPF app, generates the tile
assets, fills `msix\AppxManifest.template.xml`, packs with MakeAppx and signs
the result:

```powershell
# development identity, for installing locally
.\scripts\build-arcade-msix.ps1

# the identity Partner Center shows under Product identity
.\scripts\build-arcade-msix.ps1 -IdentityName '12345Integral2u.SharpMindArcade' `
    -Publisher 'CN=1A2B3C4D-5E6F-7890-ABCD-EF1234567890'
```

Output lands in `SharpMind.Arcade\Release\SharpMind.Arcade.msix` (and a
`.cer` unless `-SkipSign` is passed). The package declares `runFullTrust` for
WebView2 and `internetClient` for the live showcase.

Before submitting, replace the placeholder identity and publisher with the values
from Partner Center, and replace the generated tile art if a dedicated Arcade
icon is wanted. The app is self-contained unless `-FrameworkDependent` is used.
WebView2 Evergreen Runtime is required on the target machine (it ships with
Windows 11 and most current Windows 10 installs).
