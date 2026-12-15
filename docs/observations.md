# Client observations · 1.2.0 development builds

[Engineering notes](engineering.md) · [中文技术笔记](engineering.zh-CN.md) · [1.2.5 verification](verification.md)

Selected rows from instrumented single-player runs on Barotrauma 1.15.38.1. Different builds and fixtures were used. The lab column is a SHA-256 prefix of the corresponding instrumented plugin. OBS denotes a measured event with no verdict. Coordinates and travel are in game display units. Frames refer to the local scenario. These records include the failed ladder run. They do not establish live results for the release DLL.

| Run | Lab | Check | Result | Recorded values |
| --- | --- | --- | --- | --- |
| L1 | `dfb2fb8d12f3` | `LADDER_HATCH` | OBS | `open=True gap=1.00 above=-97.2 angle=89.9 speedY=0.00 targetY=0.00 width=128` |
| L1 | `dfb2fb8d12f3` | `LADDER_HATCH` | OBS | `open=True gap=1.00 above=-97.0 angle=89.9 speedY=-0.01 targetY=1.80 width=128` |
| L1 | `dfb2fb8d12f3` | `LADDER_HATCH` | OBS | `open=True gap=1.00 above=-97.2 angle=89.9 speedY=-0.00 targetY=1.80 width=128` |
| L1 | `dfb2fb8d12f3` | `veteran-climb` | FAIL | `dx=-10.7 dy=0.1 top=4.0 speed=1.500 climbed=True water=False grounded=True` |
| L1 | `dfb2fb8d12f3` | `ladder-deck` | FAIL | `open=True above=-97.2 climbed=True` |
| L1 | `dfb2fb8d12f3` | `ladder-release` | PASS | `angle=89.9 above=-97.2 ground=True` |
| L2 | `56ae46b3540d` | `LADDER_HATCH` | OBS | `open=True gap=1.00 above=-97.2 angle=89.9 speedY=0.00 targetY=0.00 width=128` |
| L2 | `56ae46b3540d` | `LADDER_HATCH` | OBS | `open=True gap=1.00 above=-30.3 angle=0.1 speedY=1.21 targetY=1.80 width=128` |
| L2 | `56ae46b3540d` | `LADDER_HATCH` | OBS | `open=True gap=1.00 above=223.2 angle=0.1 speedY=1.36 targetY=1.80 width=128` |
| L2 | `56ae46b3540d` | `veteran-climb` | PASS | `dx=-10.0 dy=320.4 top=318.2 speed=2.153 climbed=True water=False grounded=False` |
| L2 | `56ae46b3540d` | `ladder-deck` | PASS | `open=True above=223.2 climbed=True` |
| L2 | `56ae46b3540d` | `ladder-release` | PASS | `angle=90.0 above=154.8 ground=True` |
| E13 | `91959fdf93dc` | `escort-exit` | PASS | `series=0 human=101 follower=140 grant=True wrong=False consumed=True distance=186.9` |
| E13 | `91959fdf93dc` | `escort-exit` | PASS | `series=1 human=51 follower=59 grant=True wrong=False consumed=True distance=176.6` |
| E13 | `91959fdf93dc` | `escort-exit` | PASS | `series=2 human=51 follower=94 grant=True wrong=False consumed=True distance=207.2` |
| E13 | `91959fdf93dc` | `escort-enter` | PASS | `series=3 human=208 follower=310 grant=True wrong=False consumed=True distance=-1.3` |
| E13 | `91959fdf93dc` | `boundary-goto` | PASS | `frames=120 source=True grant=False crossed=False held=True order=goto open=True` |
| E13 | `91959fdf93dc` | `boundary-patrol` | PASS | `frames=120 source=True grant=False crossed=False held=True order=patrol open=True` |
| E13 | `91959fdf93dc` | `boundary-guard` | PASS | `frames=120 source=True grant=False crossed=False held=True order=guard open=True` |
| E13 | `91959fdf93dc` | `boundary-roam` | PASS | `frames=120 source=True grant=False crossed=False held=False order=roam open=True` |
| E13 | `91959fdf93dc` | `boundary-attack` | PASS | `frames=120 source=True grant=False crossed=False held=False order=roam open=True` |
| E13 | `91959fdf93dc` | `boundary-eat` | PASS | `frames=120 source=True grant=False crossed=False held=False order=roam open=True` |
| E13 | `91959fdf93dc` | `boundary-return` | PASS | `frames=120 source=True grant=False crossed=False held=True order=return open=True` |
| E13 | `91959fdf93dc` | `escort-revoke-closed` | PASS | `human=45 distance=59.7 grant=True invalid=True cleared=True reused=False crossed=False` |
| E13 | `91959fdf93dc` | `escort-revoke-distant` | PASS | `human=46 distance=1209.1 grant=True invalid=True cleared=True reused=False crossed=False` |
| E13 | `91959fdf93dc` | `escort-timeout-clock` | PASS | `held=True elapsed=8.000 native=0 open=1.00` |
| E13 | `91959fdf93dc` | `escort-revoke-timeout` | PASS | `human=45 distance=240.2 grant=True invalid=True cleared=True reused=False crossed=False` |
| E13 | `91959fdf93dc` | `escort-revoke-departed` | PASS | `human=45 distance=158.2 grant=True invalid=True cleared=True reused=False crossed=False` |
| E13 | `91959fdf93dc` | `escort-revoke-dead` | PASS | `human=39 distance=96.0 grant=True invalid=True cleared=True reused=False crossed=False` |
| M7 | `b1d8426a742c` | `matrix-with-controls` | PASS | `native=36 switched=36` |
| M7 | `b1d8426a742c` | `escape-removed-guard` | PASS | `removed=True order=guard stance=passive state=Idle delay=0.000` |
| M7 | `b1d8426a742c` | `escape-injured-guard` | PASS | `damage=2.00 changed=True state=Escape final=Escape delay=1.171/1.171` |
| B11 | `91959fdf93dc` | `animal-owner` | PASS | `nativeTicks=91` |
| B11 | `91959fdf93dc` | `doctor-autonomous` | PASS | `nativeTreatments=1 vitality=-4.00->0.00 cpr=0` |
| P5 | `acdb64a79b31` | `relation-body-cleared` | PASS | `proof=False exact=True empty=True restored=False legal=False` |
| P5 | `acdb64a79b31` | `relation-body-truce` | PASS | `proof=False exact=True empty=True restored=False legal=False` |
| P5 | `acdb64a79b31` | `relation-body-enemy` | PASS | `proof=True exact=True empty=False restored=True legal=True` |
| P5 | `acdb64a79b31` | `relation-revive-truce` | PASS | `clear=True dead=True exact=True hostile=False` |
| P5 | `acdb64a79b31` | `relation-revive-enemy` | PASS | `clear=True dead=True exact=True hostile=True` |
| Q4 | `77e29f28f167` | `barrier-resume` | PASS | `resumed=360 waiting=241 ignored=True state=Follow order=guard stance=passive wrong=False` |
| Q4 | `77e29f28f167` | `barrier-open-control` | PASS | `ready=True openFrame=18 arrived=86 order=stay dx=224.7 remaining=51.0 wrong=False` |
| Q4 | `77e29f28f167` | `barrier-target-deleted` | PASS | `selected=True alive=True removed=True order=guard stance=passive locks=1` |
| Q4 | `77e29f28f167` | `barrier-manual` | PASS | `delta=0 order=guard stance=passive` |
| Q4 | `77e29f28f167` | `barrier-ward` | PASS | `order=guard active=True leader=True` |
| D6 | `680979f9fdbb` | `drift-rope-wait` | PASS | `frames=506 native=506 stunned=0 skipped=0 active=180 maxStep=0.36 grant=False power=False returned=False waiting=180 paths=0 charge=100.000/100.000 order=stay` |
| D6 | `680979f9fdbb` | `drift-water-wait` | PASS | `frames=216 native=187 stunned=30 skipped=29 active=180 maxStep=1.65 grant=False power=False returned=False waiting=180 paths=0 charge=100.000/100.000 order=stay` |
