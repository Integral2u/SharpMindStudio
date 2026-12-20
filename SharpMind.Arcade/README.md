# SharpMind Arcade

A small Windows desktop shell for the free retro games published by **SharpMind
Entertainment**. It is the companion to the web showcase at
<https://integral2u.github.io/SharpMindEntertainment/> and is intended for the
Microsoft Store as a publicity app for SharpMind Studio.

## Watch

- [SharpMind Studio in 60 seconds](https://www.youtube.com/watch?v=pfgUYzt8pVY&list=PLcjsJKYG3RwU)
- [SharpMind Studio YouTube playlist](https://www.youtube.com/playlist?list=PLcjsJKYG3RwU)

## What it does

- Opens the live showcase and shows only the **Select your cabinet** section. The
  website stays the single source of truth for the game catalogue and the games
  themselves; there is no separate game list to keep in sync. The app-mode CSS
  is applied before the page's first paint and the loading overlay waits for the
  cabinet script, so the full showcase never flashes into view.
- A slim one-line `THE ARCADE THAT BUILDS ITSELF.` banner sits at the top of the
  cabinet selection above the heading.
- Keeps a permanent header with:
  - **‹ Cabinets** — back to the cabinet selection from any game.
  - **Controls** - standard controls mapped to keyboard keys.
  - **PAD / NO PAD** - click the controller status to open the pad button
    mapping for the physical controller.
  - **♥ Support** — opens <https://github.com/sponsors/Integral2u>.
  - **Open on web ↗** — opens the current page or game in the default browser.
- Plays each game in a WebView2 with the usual keyboard controls. The keyboard
  and controller work together: header buttons do not take keyboard focus, and
  focus returns to the game after navigation, the mapping dialog and window
  activation, so connecting a pad never locks the keyboard out.
- On the cabinet selection, D-pad / left stick moves the lime highlight, **A** or
  **Start** plays the selected game, and the arrow keys + Enter/Space work too.
- Maps an Xbox/XInput controller through XInput:
  - D-pad / left stick always send the arrow keys (or menu navigation on the
    cabinet selection). Directions are fixed.
  - The **Controls** window maps the logical A, B, X, Y and Start/Menu buttons
    to keyboard keys (Space, Enter, P, R, Esc or None). Defaults: A = Space,
    B = Enter, X = R (replay), Y = P (pause), Start = Enter.
  - The **PAD / NO PAD** window assigns which physical XInput button performs
    each action (**A, B, X, Y, Start / Menu, Back / Select**, plus LB and RB) so
    non-standard controller layouts can be matched to the labels. Defaults use
    the same-named Xbox buttons.
  - The **Back** action (Back / Select by default) always returns to the cabinet
    selection from a game; it is not sent to the game.
  - Both mappings are saved to `%LOCALAPPDATA%\SharpMind\Arcade\controls.json`.
- Uses an Xbox/XInput controller. The header shows **PAD** when one is detected
  and **NO PAD** otherwise. If a third-party controller has a mode switch (XInput
  / DirectInput / Android), set it to XInput; the Pad mapping dialog shows the
  same connection status.
- The showcase header, hero, how-it's-made and footer stay out of the way in
  app mode; the one-line tagline banner heads the cabinets, and a small hint
  under the cabinet heading lists the controller and keyboard options.
- Shows a retry card if the arcade cannot be reached. It needs an internet
  connection the first time a page or game is loaded.

## Control contract

The app and the published games share the same keyboard baseline, recorded in the
SharpMind Entertainment handbook so new games keep the app mapping valid:

- Arrows / WASD move or steer.
- Space starts and restarts and is the primary action; Enter also starts and
  restarts.
- P pauses; R replays where the game supports it.
- Each game documents its actual controls on its title screen.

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

The app has its own neon joystick icon (`SharpMind.Arcade.ico`), generated by
`scripts\ArcadeMark.ps1`. The same mark produces the Store tile assets; replace
it there if a different Arcade icon is wanted. Before submitting, replace the
placeholder identity and publisher with the values from Partner Center. The app
is self-contained unless `-FrameworkDependent` is used. WebView2 Evergreen
Runtime is required on the target machine (it ships with Windows 11 and most
current Windows 10 installs).
