# PGST Native Duel

[Download the Windows installer](https://github.com/MEGO874/PGST-Duel/releases/latest/download/PGST-Setup.exe) · [Releases and checksums](https://github.com/MEGO874/PGST-Duel/releases) · [По-русски](README.ru.md)

Play the opening duel of [PUKEY GODDESS SHOT TRICK](https://store.steampowered.com/app/4150720/) against a Steam friend. Take turns dealing drinks, playing tricks and picking glasses. Each player has a private hand and a first-person view of the same table. This unofficial PvP mod uses the game's own UI, cameras, animations and card effects.

## Start a match

Both players need Windows x64, .NET Framework 4.8, about 2 GB of free space, separate Steam accounts on each other's friends list and their own installed game. The supported Steam build is **27263398** (1.0.1.3088). Close the game and keep Steam online.

1. On each PC, run **PGST-Setup.exe** and select **Install and play**. If detection fails, browse to the original game folder. Keep the duel folder outside the original game. Next time, use the **PGST Native** desktop shortcut or run `PGST-Native.exe` in the install folder.
2. **Host** — select **Duel → Host on Steam** or press **F5**. Send the copied `N4-` code privately to your friend.
3. **Guest** — copy the full code, then select **Duel → Join with code** or press **F6**. The match starts automatically. Both players should use the same release.

Press **F9** on both PCs for a rematch. **F8** cancels or returns to the menu. After a disconnect, make a new room. Play with a trusted friend. The clients exchange hidden drink data to resolve effects. They do not transmit hand contents, private checks or mouse movement.

The installer offers English and Russian. The duel menu and HUD follow the game's language, using English outside Russian. Steam may show Spacewar while connected because the companion uses Steam AppID 480. The isolated game runs with `-nosteam`.

## How turns work

- The host deals and plays first in odd rounds. The bartender opens even rounds. Both start at 2/15. Accept or reroll the deal, play eligible tricks, then choose a drink. The second player acts on the updated table.
- You can target a reserved glass with a trick. You cannot drink it twice. If the second player doubles a reserved 5, the first player drinks 10 before personal modifiers. Both drinks resolve after both players commit.
- A successful Bell gives the opponent a second glass if available. A skipped drink takes priority. If both Bells succeed, the earlier cast gets the last free glass. Two Hands requires two available glasses. A broken glass stays out of play.
- The glass timer is 30 seconds. A timeout picks an available glass at random. A lost connection can let the game's AI finish the current animation.

## Update or remove

Setup defaults to `%LOCALAPPDATA%\PGST Native`. Run the installer again with the same destination and choose **Update / repair** or **Uninstall**. For a portable 0.4 upgrade, select the directory containing your existing `PGST-Native.exe`. The unsigned installer is distributed with a SHA-256 checksum on the release page.

Setup verifies the game build, copies files into `local\PGST-Native` under the destination and isolates duel saves in `%USERPROFILE%\AppData\LocalLow\PGSTNative01\PUKEY_GODDESS_SHOT_TRICK`. The original Steam installation and single-player profile stay separate. Updates back up replaced files in `Previous`. Removal leaves profiles, backups, logs, the downloaded installer and unrecognized files in place.

## Scope and testing

This is an experimental two-player duel. It includes ten active tricks with a modified draw order and the Double rule. Both cameras use the native player view. Dialogue and animation timing can differ. Story co-op, shared pause and joining mid-match are outside this release.

Two local game clients with separate profiles completed a seven-round test of the ten tricks, including both Bell outcomes. The transport was tested under packet loss and short partitions. Separate Steam accounts across the internet, physical input and every card combination remain unverified.

## Build and test

From the repository root, run PowerShell on Windows with .NET Framework 4.8. The build downloads the official [UE4SS v4.0.0](https://github.com/UE4SS-RE/RE-UE4SS/releases/tag/v4.0.0) archive and checks its pinned SHA-256. The game is only required for installation and in-game tests.

```powershell
.\build.ps1
# Output: release\PGST-Setup.exe and release\SHA256.txt
```

For network and in-game tests, clone [Co-op Anything](https://github.com/cranebeaker/coop-anything) next to this repository. Python 3 runs the test scripts. The table test needs `lupa==2.6`. The Steam mock needs MSVC x64 and the Windows SDK. The setup test creates a disposable shortcut inside its test folder.

```powershell
.\build.ps1 -TestBuild
.\local\InstallChecks.exe "local\qa-$([guid]::NewGuid().ToString('N'))" setup
python -I -B tests\test-native.py ..\coop-anything
python -I -B tests\test-link.py
python -I -B tests\test-mock.py
python -B tests\table.py
.\tests\game.ps1 -Scenario suite
```

## Credits and license

Built using the [Co-op Anything](https://github.com/cranebeaker/coop-anything) playbook. The mod source is [MIT licensed](LICENSE). The bundled UE4SS loader retains its own MIT notice, installed as `ue4ss\LICENSE`. No game assets, game executables or Steam libraries are distributed. This is an independent community project.
