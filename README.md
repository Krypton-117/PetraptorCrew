# Petraptor Crew · 迅猛龙船员

<img align="right" src="docs/cover.jpg" width="214" alt="Teal raptor insignia against a sonar dial">

Raise a pet mudraptor from a hatchling to a veteran. Send it to escort a diver, carry salvage in a pack or take control yourself and tow an injured crewmate home.

**Barotrauma 1.15.38.1 and later 1.15 hotfixes (1.15.40.0 tested) · Windows x64 · Single-player campaign**

[Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3856794659&l=english) · [中文说明](README.zh-CN.md) · [Creature crew architecture](docs/creature-crew.md) · [Download v1.2.7](https://github.com/Krypton-117/PetraptorCrew/releases/tag/v1.2.7)

## One animal controller, one persistent crew record

The central design problem is how to give a creature a career without replacing its instincts. A raptor uses the game's `EnemyAIController` for autonomous behavior. The crew record provides a name, job, XP, talent progression, a place on the roster and saved identity.

**Giving an order changes what the animal prioritizes.** When a diver needs an escort, the diver becomes a follow target. If an eligible enemy threatens the diver, defending them can outweigh following. The same animal AI considers perception, memory, distance and survival. The order also limits eligible targets and where the raptor may go. No human AI runs alongside it.

**Taking control** from the roster pauses that autonomous update. When you switch back, the raptor clears held inputs and reassesses its order.

The [engineering guide](docs/creature-crew.md) walks through controller handoff, corpse provenance, airlock crossings, growth and a rendering bug caused by giving an animal a human career record. The current implementation targets pet mudraptors. Other species require explicit adaptations.

### Inside the implementation

[Code walkthrough](docs/engineering.md) · [Related mods and acknowledgments](docs/prior-art.md) · [Client measurements](docs/observations.md)

The first veteran we tested selected a ladder and tried to climb. Its vertical travel was 0.1 display units. Following the animation and interaction calls revealed two separate axes that needed attention. The [walkthrough](docs/engineering.md#why-the-raptor-turns-upright) shows what changed and how we measured it.

[![Ladder test and collider orientation](docs/ladder-en.png)](docs/engineering.md#why-the-raptor-turns-upright)

**Roadmap.** We plan to adapt **every vanilla creature** for crew service, each with **species-specific items and a way to recruit it**. The pet mudraptor is the first supported species. Thanks to the [pet AI, growth and non-human character modders](docs/prior-art.md) who explored these questions before us.

## First voyage

1. Back up the campaign and its rolling backups. Exit the game before updating. Use one installation of Petraptor Crew at a time.
2. Subscribe on the [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3856794659&l=english) or install the local release. For a local install, extract the **win64** release archive under the game's `LocalMods` folder so that `LocalMods/PetraptorCrew/filelist.xml` exists. For an upgrade, move the old package outside `LocalMods` first. The optional [installer](tools/install.ps1) supports version backups.
3. Enable the mod and review the game's native plugin prompt. Review the source and approve only if you trust the plugin. Start with a campaign copy. Avoid saving a campaign with a raptor while the mod is missing.
4. Already have a Petraptor egg? Put **Saline** inside and wait for it to hatch. To make one, unlock the Assistant talent **The Friends We Made**, then combine a Mudraptor Egg and a Dementonite Cluster at a Medical Fabricator. Open **Raptor orders** above the inventory, choose a human leader and select **Follow**.
5. Select the raptor on the crew list for direct control. Aim with the right mouse button and attack with the left. Hold Shift for a ram. Bite and ram recover separately. With a loaded mouth on land, the alternate action is a kick.

## Life aboard

- Five bodies from juvenile to veteran, four talent branches and 24 talents. A level-up sets the next growth stage for a campaign transition.
- Separate stance and order controls, packs, guard duty, service records and a memorial. Bring companions aboard before leaving.
- Shell reinforcement, cargo packs, tactical collars, tether controllers and treatment by human medics.
- Direct control raises the ambient-light floor to about 35% for the raptor. It creates no light source and does not change thermal sensing or line of sight.
- On land, thermal sensing highlights obscured living beings within 10 m. Underwater, sound and echo bearings appear at the screen edges. Hydrophone hearing stays on.
- English, Simplified Chinese, Traditional Chinese, Japanese and Russian. The plugin UI has an English fallback.

## Build and test

Use PowerShell 7, a .NET SDK with C# 10 support and a local copy of the exact Windows game version above. Python 3.10+ runs the text checks. The shipped game supplies the assembly references. From the repository root run the following with your game path.

```powershell
$game = Read-Host 'Barotrauma directory'
pwsh -NoProfile -File tools/compile.ps1 -Game $game
pwsh -NoProfile -File tools/verify.ps1 -Game $game
```

The release assembly is `obj/PetraptorCrew.dll`. For a development install, copy it alongside `filelist.xml`, `PluginInfo.xml`, `Content`, `Assets` and `Localization` in a separate local package. The verification script uses an isolated temporary directory. It never launches a campaign. See [test scope](docs/verification.md) and the [changelog](CHANGELOG.md).

Multiplayer, dedicated servers, gene adaptation and interoperability with third-party AI mods are outside the supported scope. Report issues with the game and mod versions, language, growth stage, armor state and reproduction steps. Keep personal saves private.

[MIT](LICENSE) covers the original project contributions. [Third-party notices](NOTICE.md) explain the game and dependency boundaries.
