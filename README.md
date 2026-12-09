# IExpectYouToDie3_bhaptics
bhaptics support for I Expect You To Die 3: Cog in the Machine

Built on the same hooks as my [IEYTD2 mod](https://github.com/floh-bhaptics/IExpectYouToDie_bhaptics), since the third game shares most of its code base, plus a mirror of the game's own controller vibrations onto the arm sleeves.

## Installation
1. Get the [MelonLoader installer](https://melonwiki.xyz/#/?id=automated-installation) and install **nightly build 0.7.4-ci.2687** on your game executable. The game runs on Unity 6, which the stable MelonLoader releases (0.7.3 and older) don't support yet.
2. Download the [latest release](https://github.com/floh-bhaptics/IExpectYouToDie3_bhaptics/releases/latest/download/IExpectYouToDie3_bhaptics.zip) of the mod and unzip the contents into the "Mods" directory in your game folder.
3. Start the game. There should be a heartbeat on startup to show you that the mod is working.

## Featured effects
- Gun recoil on arms and vest (hand that holds the weapon)
- Telekinesis on the arms while holding something with it
- The game's own controller vibrations on the arms (grabbing, sockets, buttons, breaking, reeling in, ...)
- Getting shot (directional), hit by arrows/darts, lasers
- Explosions: caught in the blast, or nearby (intensity by distance)
- Damage over time: gas, suffocation and drowning (with heartbeat), fire, Kinesium implant damage, the mine drill. Slow deaths like the poison trap build up over time instead of running nonstop
- Instant deaths: electrocution, crashes and collisions, blows to the head, stabbing, blades
- Eating, drinking, smoking
- Level-specific: submarine shaking and hull breach, crane explosion and breaking, bubble gum

## Settings
In `UserData/MelonPreferences.cfg`, category `IExpectYouToDie3_bhaptics`:
- `LogHapticEvents`: log every played event and the hook that triggered it
- `LogGameAssets`: log all haptics and damage assets the game loads (to find names for new effects)
- `MirrorControllerHaptics`: play the game's controller vibrations on the arms (default on)
- `ControllerHapticsIntensity`: intensity factor for those (default 1.0)
- `IgnoredControllerHaptics`: comma-separated haptics asset names (or parts) that should not be mirrored

## Building
Set `GameDir` in the .csproj if your game is not in `F:\SteamLibrary\steamapps\common\I Expect You To Die 3`.
The build copies the DLLs into the game's `Mods` folder and creates `Releases\IExpectYouToDie3_bhaptics.zip`.