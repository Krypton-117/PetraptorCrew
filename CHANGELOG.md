# Changes

## 1.2.7

- Support Barotrauma 1.15.38.1 and later 1.15 hotfixes. Rebuild against the installed game version and retain runtime IL shape checks so incompatible hooks still fail closed.

## 1.2.6

- Add a 35% ambient-light floor while the player directly controls a registered raptor. The Harmony finalizer restores the original light values after rendering, and thermal sampling subtracts the temporary ambient delta. No light entity, thermal-threshold change or line-of-sight override is added.

## 1.2.5

- Preserve the upper head frame on all five creature rigs. A human face index in the career record could select a different area of the creature texture on every draw.
- Localize crew orders, service records, medical labels, equipment, tether notices and talents in five languages.
- Add engine-level coverage for missing armor, horizontal flips, native text pack loading and formatted labels.

## 1.2.4

Bites and rams recover independently. Each remaining time is persisted across a campaign save.

## 1.2.3 and earlier

Expanded close-contact checks, separated direct structural damage from AI orders, and refined natural shell protection. Added five growth stages, animal behavior constraints, human rescue, equipment and service history.
