# Verification for v1.2.5

The 1.2.5 test target was the Windows 1.15.38.1 client. Its public source build and Windows release produced the same DLL SHA-256, `a215f6fc1b7d3da131c02d7c85bd8a6122212e9d86095b98fc4e916fdcf13d78`. The 1.2.7 hotfix is separately rebuilt and checked against the installed 1.15.40.0 client; see its changelog for the exact scope.

| Check | Result and boundary |
| --- | --- |
| Head tile selection | Old build reproduced the wrong frame on all five stages. Fixed build preserved it on repeated draws with three negative controls. Synthetic character fixtures call the game method. |
| Crew portraits | 18 combinations across five stages, both orientations and attached or missing plates where applicable. Recorded at the sprite boundary before GPU output. |
| Localization | 176 keys per language, 880 native reads, three formatted strings in each language. Numeric and placeholder parity checked separately. |
| Package loading | 24 entries parsed, four derived species merged with native game XML, 148 patch targets registered and unregistered in an isolated process. |

The isolated graphical client did not reach a campaign during this release check. Real gameplay images used for promotion come from earlier development builds. The checks above do not establish final visual appearance, font fit, multiplayer support or Steam achievement behavior.

[Earlier instrumented client observations](observations.md) include the unsuccessful and successful ladder trials, changes in target eligibility, medical treatment and a blocked route. Their recorded build identifiers distinguish them from the 1.2.5 assembly.

## Manual checks for players and maintainers

Use a copy of a campaign. Check the upper jaw, eyes, lower jaw, armor and roster portrait facing both ways. Repeat after a natural plate detaches. On later growth stages, inspect the portrait before and after a voyage. Confirm that human faces and wild creatures are unchanged. Try switching control, escorting a diver through an airlock and receiving medical treatment. Report the version, stage, equipment and reproduction steps.
