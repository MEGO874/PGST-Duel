# PGST Native Duel

[Releases and checksums](https://github.com/MEGO874/PGST-Duel/releases) · [По-русски](README.ru.md)

These instructions cover 0.5.1. For a local build, use `release\PGST-Setup.exe`.

Play the opening duel of [PUKEY GODDESS SHOT TRICK](https://store.steampowered.com/app/4150720/) against a Steam friend. Take turns dealing drinks, playing tricks and picking glasses. Each player has a private hand and a first-person view of the same table. This unofficial PvP mod uses the game's own UI, cameras, animations and card effects.

## Start a match

Both players need Windows x64, .NET Framework 4.8, about 2 GB of free space, separate Steam accounts on each other's friends list and matching copies of the game. Supported Steam builds are **27430232** (1.0.2.3104) and **27263398** (1.0.1.3088). Close the game and keep Steam online.

1. On each PC, run **PGST-Setup.exe** and select **Install and play**. If detection fails, browse to the original game folder. Keep the duel folder outside the original game. Next time, use the **PGST Native** desktop shortcut or run `PGST-Native.exe` in the install folder.
2. **Host** — select **Duel → Host on Steam** or press **F5**. Send the copied `N6-` code privately to your friend.
3. **Guest** — copy the full code, then select **Duel → Join with code** or press **F6**. The match starts automatically. Both players should use the same release.

Press **F9** on both PCs for a rematch after the result is saved. **F8** cancels or returns to the menu. After a disconnect, make a new room. Play with a trusted friend. The clients exchange hidden drink data to resolve effects. They do not transmit hand contents, private checks or mouse movement.

The installer offers English and Russian. The duel menu and HUD follow the game's language, using English outside Russian. Steam may show Spacewar while connected because the companion uses Steam AppID 480. The isolated game runs with `-nosteam`.

## How turns work

- The host deals and plays first in odd rounds. The bartender opens even rounds. Both start at 2/15. Accept or reroll the deal, play eligible tricks, then choose a drink. The second player acts on the updated table.
- You can target a reserved glass with a trick. You cannot drink it twice. If the second player doubles a reserved 5, the first player drinks 10 before personal modifiers. Both drinks resolve after both players commit.
- A successful Bell gives the opponent a second glass if available. A skipped drink takes priority. If both Bells succeed, the earlier cast gets the last free glass. Two Hands requires two available glasses. A broken glass stays out of play.
- The glass timer is 30 seconds. A timeout picks an available glass at random. A lost connection can let the game's AI finish the current animation.

## Duel progression

Both players start a fresh host world at level 1. Each earns individual XP when both clients agree on a completed duel. A rematch uses the updated level, alcohol limit and hand size. Both still start each match at 2 current alcohol. Card effects that change a limit apply to that match.

The host keeps one campaign for the account. Returning friends load their own XP and match record. A different friend gets a new profile in the same campaign. Hosting from a different account opens that account's own campaign.

With the game closed, back up or transfer the host account folder under `%LOCALAPPDATA%\PGST Native\Saves\v1`. Keep `campaign.json` and its `.bak` together. Use the same host Steam account after transferring. If the main file is damaged and there is a valid backup, the host can choose recovery with F9. An unfinished match won't award XP. A failed write can be retried with F9 before starting a rematch.

## Update or remove

Steam updates the original game. On launch, PGST Native detects the Steam copy, verifies the build and updates changed files in the separate duel copy. A new Steam build requires a compatible mod release. Both players need 0.5.1 and the same game build to share an invitation.

If the game asks you to add the host, accept the friend request on the Steam accounts you use for this match. The host presses F5 for a fresh code, and the guest copies it and presses F6.

Setup defaults to `%LOCALAPPDATA%\PGST Native`. Run the installer again with the same destination and choose **Update / repair** or **Uninstall**. For a portable 0.4 upgrade, select the directory containing your existing `PGST-Native.exe`. The unsigned installer is distributed with a SHA-256 checksum on the release page.

Setup verifies the game build and creates a separate game copy at `local\PGST-Native`. The copy uses a separate game profile in LocalLow. The host campaign lives in the Saves folder described above and survives reinstall or removal.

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

Run `.\tests\campaign.ps1` for the save tests and the two-client match, rematch, process restart and disconnect. The runner uses its own campaign folder and separate game profiles.

## Credits and license

Developed with OpenAI Codex and the [Co-op Anything](https://github.com/cranebeaker/coop-anything) playbook. The mod source is [MIT licensed](LICENSE). The bundled UE4SS loader retains its own MIT notice, installed as `ue4ss\LICENSE`. No game assets, game executables or Steam libraries are distributed. This is an independent community project.
