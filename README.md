# SE2PulseScan: Ore sonar pulse

A plugin from Keen's SE2 Prototype Hub catalog
([KeenSoftwareHouse/PrototypeHubCatalogPublic](https://github.com/KeenSoftwareHouse/PrototypeHubCatalogPublic), MIT),
rebuilt from source so it builds for Space Engineers 2 **4.0.0.3169** and runs alongside the other
Prototype Hub plugins.

Keys: Middle mouse with hand drill, R radial.

## About this version

These are Keen's Prototype Hub plugins, reworked a bit by me so that all six can be installed and enabled together
in the same SE2 game without crashing or tripping over each other. Keen's builds were made one at a time; enabled
together they fought over the same keys and the mouse. What I changed:

- Fixed key clashes: Ship Recall moved to Numpad1/Numpad2, NightVision moved to O.
- Only one mouse-driven mode (Cable, Conveyor Sketch, Ship Recall, Shipyard) runs at a time; turning one on turns the
  others off, and PulseScan stays quiet while any of them is active.

The other plugins in the set:
[SE2Cable2](https://github.com/yellow5111/SE2Cable2),
[SE2ConveyorSketch](https://github.com/yellow5111/SE2ConveyorSketch),
[SE2NightVision](https://github.com/yellow5111/SE2NightVision),
[SE2PulseScan](https://github.com/yellow5111/SE2PulseScan),
[SE2ShipRecall2](https://github.com/yellow5111/SE2ShipRecall2),
[SE2Shipyard](https://github.com/yellow5111/SE2Shipyard).
Original plugins and code by Keen Software House, MIT licence (see `LICENSE.txt`).

## Changes from Keen's build

- Source recovered from the published 4.0.0.3169 DLL.
- `Shared/ModeLock.cs`: the Prototype Hub plugins that take the mouse (Cable, Conveyor Sketch, Ship Recall, Shipyard)
  share one slot, so switching one on turns the others off, and PulseScan ignores presses while any is on.

## Build

```
dotnet build -c Release -p:Game2="<SE2 install>\Game2"
```

`Game2` falls back to `SE2Bin`, then the Steam registry entry. The output folder is the whole plugin
(`SE2PulseScan.dll` and `0Harmony.dll`).
