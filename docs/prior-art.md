# Related work and acknowledgments

[简体中文](prior-art.zh-CN.md) · [Engineering notes](engineering.md) · [Client observations](observations.md)

Thank you to the modders who explored pet AI, playable creatures and non-human characters. Their public pages describe what it means to follow a crewmate, what can go wrong on a ladder and why a companion needs a stable identity after a reload. The table pairs their published designs and limitations with the choices we made for this raptor.

## Pets, growth and orders

| Authors and project | Earlier work | Direction in Petraptor Crew |
| --- | --- | --- |
| Impulse and Tuxlion · [Pet Mudraptor](https://steamcommunity.com/sharedfiles/filedetails/?id=2439485378) | Hatch a mudraptor, raise it and let it defend the crew | Keep the animal controller, add the partner to the roster and allow the player to take and release control |
| Deinonycorvus · [More and Larger Petraptors](https://steamcommunity.com/sharedfiles/filedetails/?id=3261659052) | Growth through armor stages up to veteran and a treatment interface | Use career levels and voyage settlement to select a body. Preserve identity, injuries and equipment. Let the native medic choose and treat the patient |
| 2941363192 · [PetDolls](https://steamcommunity.com/sharedfiles/filedetails/?id=3131063787) | Pet AI follows a bonded owner. The author describes stalled pathfinding | Track displacement, best distance and newly passed waypoints separately. Stop steering, warn and resume the prior assignment where appropriate |
| Ms.CookieS · [MsCookieS的画皮宠物](https://steamcommunity.com/sharedfiles/filedetails/?id=3351352351) | Pet AI alongside jobs, leveling, equipment and control. The author highlights the importance of submarine waypoints | Reuse navigation through physical openings. Adapt collider orientation, ladder grip and formation yielding to the mudraptor. Missing or broken waypoints can still limit reachability |
| 法莎莉雅 · [PetRemote](https://steamcommunity.com/sharedfiles/filedetails/?id=3838426469) | Follow, wait and combat controls, with a one-time relocation for follow | Keep a persistent leader, follow actual routes and allow autonomous exterior passage only after observing a human cross the same opening |

## Playable species and frameworks

- [Playable Mudraptor (Magenta Mix)](https://steamcommunity.com/sharedfiles/filedetails/?id=2852819097) by Magenta and Nessy builds on Elly's playable job. Its page discusses single-player team behavior and ladder limitations. We separate allegiance, job and controller checks and tested a veteran climbing through an open hatch. See the [ladder case study](engineering.md#why-the-raptor-turns-upright).
- [Non-Human Races Base](https://steamcommunity.com/sharedfiles/filedetails/?id=3232309069) by finger provides character selection and a [species registration guide](https://github.com/tontyGH/NonHumanRaces/wiki/Adding-a-Species). Our entry point is a pet already hatched on the player's side, with its animal controller intact.
- [SpeciesConversionFramework](https://steamcommunity.com/sharedfiles/filedetails/?id=3850091605) by 鸽咕鸡 provides job-based species conversion. Its changelog describes duplicate characters restored through creature serialization. We remove each recruited member from ordinary creature saving and rebuild it through the crew record.

The comparisons describe public project pages. We have not benchmarked these mods against one another. They are independent projects, with no installation requirement or compatibility promise here. We appreciate the authors who documented failures, wrote tutorials and shared their work.

## Where we are heading

Our long-term goal is to support **every creature in the base game** as a crew member. Each species will have **its own way to join and its own items**. Body size, habitat, diet and native actions will guide its role on a voyage. Version 1.2.5 currently supports the pet mudraptor. The other species are planned.
