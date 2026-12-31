# Project Name

> **VR Course - Politecnico di Torino (Group 05)**

## Internal Project Name
`Sportello 3` <!-- Or your team's chosen project code name -->

## Synopsis
A low-poly cartoon post office simulation game where you single-handedly run Counter 3, manage stressful daily tasks, and learn empathy from the other side of the glass.

## Documents
- [A0 Working Document](https://docs.google.com/document/d/1J_Vj0ssz6_BSogGdFrTCUpvoGugs84Q9o7FkACSTDjw/edit?usp=sharing)
- Reference images (`Blueprint.jpg`, `poste_italiane.jpg`, `poste_italiane2.jpg`) are in the [`Docs/`](Docs/) folder.

## External Assets

The building (`Post office.fbx`), counters, desks, shelves, parcel boxes, safe, and other props were modeled in Blender by the team. The assets and packages below are not handmade:

### External 3D Assets
- **Desk aloe plant (`Assets/Models/Plants/DeskAloe.fbx`)**: free model from [Sketchfab](https://sketchfab.com/).
- **Office potted palm (`Assets/Models/Plants/PlantOffice.fbx`)**: free model from [Sketchfab](https://sketchfab.com/) (placed in the boss office and main hall; soil mesh normals inverted into `Assets/FlippedMeshes/PlantOffice_Soil_Flipped.asset`).

### External Fonts
- **Pixelzone (`Assets/Fonts/Pixelzone.ttf`)**: free font from [1001 Fonts](https://www.1001fonts.com/pixelzone-font.html) (CC0 1.0 Universal), used for the coffee machine digital display and the safe LCD (`Assets/Fonts/CoffeeDisplay_Pixelzone.asset`).

### External Unity Packages & Tools
- **XR Interaction Toolkit Starter Assets & XR Interaction Simulator**: [Unity Package Manager](https://docs.unity3d.com/Packages/com.unity.xr.interaction.toolkit@3.3/manual/index.html)
- **Starter Assets - First Person Character Controller**: [Unity Asset Store](https://assetstore.unity.com/packages/3d/characters/first-person-third-person-character-controllers-196526) (used for the desktop fallback)
- **Graphy** by Tayx: [GitHub](https://github.com/Tayx94/graphy) (runtime FPS/memory monitor)
- **In-game Debug Console** by yasirkula: [GitHub](https://github.com/yasirkula/UnityIngameDebugConsole) (in-game log viewer)
- **Meta XR Audio SDK (`com.meta.xr.sdk.audio`)**: Unity Asset Store / Meta XR Audio spatializer plugin (HRTF binaural 3D spatialization)

### External Audio Assets
- All external sound effects, ambience, and background music (SFXMint, Pixabay, Freesound) are documented with full source URLs, licenses, attributions, and modifications in [`Assets/Audio/CREDITS.md`](Assets/Audio/CREDITS.md).

### AI-Generated Models & Textures
Generated through Blender and texture scripts written with Gemini and Claude:
- Ticket dispenser (`ticket_despenser.fbx`)
- Printer (`Stampante.fbx`)
- Back-wall office furniture (`armadio_scorrevole_alto.fbx`, `mobile_scorrevole_basso.fbx`, `mobile_stampante.fbx`, `scaffale_ufficio.fbx`)
- Coffee machine (`distributore_caffe_v2.fbx`)
- Chairs (`sedia_operatore.fbx`, `sedia_cafe_fix.fbx`, `sedia_capo.fbx`, `sedie_filafbx.fbx`)
- Wall texture (`Poste_LowPoly_*`)

## Assignment 3: Interaction

**Scene to open:** `Assets/Scenes/A3-Interaction.unity`  
**Setup:** Composition of scenes. Pressing Play in `A3-Interaction.unity` loads `A2-Environment` and `A2-Lighting` additively through `A3SceneLoader` (all three are in Build Settings, with `A2-Lighting` as the active lighting scene).  
**Project type:** VR (with a Desktop first-person fallback)

### Four decisions
- **Sensor:** `NearFarInteractor` from the XR Interaction Toolkit (near grab + far ray) on both VR hands, plus a center-screen `Physics.Raycast` (`DesktopRaycaster`) in desktop mode. Ray + near grab works for both small props and larger furniture without cluttered trigger volumes.
- **Signifier:** Hover tint and light emission applied through `MaterialPropertyBlock` in `InteractableBase` (triggered by both XRI hover and the desktop raycast, with optional per-material submesh filtering via `highlightMaterialName` so only the handle highlights on multi-material meshes like the counter gates), plus `[   ]` brackets around the crosshair in desktop mode. Only interactable objects show the cue.
- **Contract:** `Interactable` interface and abstract `InteractableBase` class (`Assets/Scripts/Interactable.cs`, `Assets/Scripts/InteractableBase.cs`), which hook into `XRBaseInteractable` events and keep the sensing code independent of specific object types.
- **Feedback:** Each object's movement or state change is visible on its own (picking up and throwing boxes/plants, drawers sliding out, sitting down on chairs, safe LCD text with red/green status and handle/door movement, doors swinging). `InteractableBase` and the interactable scripts also expose audio clip slots.

### XR Interaction Toolkit interactions
| Object | Interaction used | What happens |
| --- | --- | --- |
| 10 numbered parcels (`Parcel_067_Palla` .. `Parcel_940_Prisma`, warehouse) & `DeskAloe` (counter plant) | `XRGrabInteractable` (`GrabbablePhysicsObject`, `ParcelData`, `Instantaneous`, `Dynamic Attach`, `FarAttachMode.Near`) | Pulls the object to your hand on grab, follows your movement, and lets you place or throw it with physics (Desktop: `E` / Left-Click to grab, `E` / Right-Click to place, `G` / Left-Click to throw). Each parcel has a fixed 3-digit code printed on its label texture matching one of the 4 shelf ranges (`0–249`, `250–499`, `500–749`, `750–999`). |
| `nastro_trasportatore` (`Conveyor_Button`, `Conveyor_LED`, `Conveyor_Rollers`, `Conveyor_Curtain`, warehouse) | `XRSimpleInteractable` (`ConveyorController`, `ConveyorButton`, `ConveyorCurtain`) | Interactive parcel roller conveyor: press the power button (animated push + green/red emissive LED) to smoothly spin up/down the 15 rollers, spawn the 10 numbered parcel prefabs behind a flexible PVC strip curtain, and transport them smoothly to the end stop. |
| `Scaffale` (`scaffale_incoming`) & `Scaffale (1)` (`scaffale_outgoing`, warehouse) | `XRSimpleInteractable` + `XRSocketInteractor` (`ParcelShelfSocket`, `ParcelShelfRowZone`, `ShelfManager`) | 4-tier numbered sorting racks (`0–249`, `250–499`, `500–749`, `750–999`, 32 slots total): aiming or holding a parcel near a shelf row previews a green (valid) or red (wrong) ghost silhouette and snaps the parcel flush onto the shelf surface on release/click. |
| `Sedia_Op` (x4), `sedia_cafe1`-`4`, `Sedia_capo` (Chairs) | `XRSimpleInteractable` (`ChairSeat`) | Moves the player onto the seat facing forward, lowers eye height, clamps desktop head yaw to `-90°..+90°`, and stands back up in a clear spot when moving/jumping (`WASD` / `Space` / Left Stick / `A` / `B`) or selecting the chair again. |
| `bancone` (`Sportello3_Cassettiera_DX/SX`, 6 drawers) & `Scrivania_capo` (`scrivania_OP.fbx`) | `XRSimpleInteractable` (`CabinetDrawerController` + `CabinetDrawer`) | Groups each drawer and handle under a pivot and slides the drawer open or closed when selected. |
| `Safe_Wall_Body` (`Safe_Numpad_Panel`, `Safe_Rotary_Handle`, `Safe_Door`, back office) | `XRSimpleInteractable` (`SafeController`, `SafeKeypadButton`, `SafeRotaryHandle`, `SafeDoorInteractable`) | Working PIN safe: press the 0-9 / `✕` / `✓` keys with live World Space TMP LCD output (`ERR` / `OPEN`), unlock with **`1234`** + `✓`, turn `Safe_Rotary_Handle` past the threshold to open `Safe_Door`, then select `Safe_Door` to close it and turn the handle back to lock. |
| `distributore_caffe_v2` (`CoffeeMachine_Button`, `CoffeeMachine_Cup`, back office) | `XRSimpleInteractable` + `XRGrabInteractable` (`CoffeeMachineController`, `CoffeeMachineButton`, `CoffeeCup`, `GrabbablePhysicsObject`) | Interactive coffee vending machine: press the red button to drop a cup into the open niche, pour coffee with tapering stream, 3D low-poly steam cubes, blinking LED, and live English LCD display (`READY` / `BREWING...` / `COFFEE READY`), then grab the cup and drink it (**`F`** on Desktop or bring to mouth in VR) with a dynamic gravity-leveled liquid mesh and impact/tilt coffee splashes (`CupSpillEffect`). |
| `water_dispenser` (`WaterDispenser_CupStack`, `WaterDispenser_Tap_Cold/Hot`, `CupSlot_Cold/Hot`, back office) | `XRSimpleInteractable` + `XRGrabInteractable` (`WaterDispenserController`, `WaterDispenserCupStack`, `WaterDispenserTap`, `WaterDispenserSlot`, `WaterCup`, `CupSpillEffect`, `GrabbablePhysicsObject`) | Interactive cold/hot water dispenser: grab cups from a finite side stack (12 cups), snap a cup under the Cold or Hot tap (by clicking the tray slot or tap on Desktop, releasing near the tray in VR, or holding it in-hand under the stream in VR), hold the tap lever to pour proportionally while the upper jug level drains (10-cup capacity) with hot steam, tray/overflow splashes, drinkable cups (**`F`** / VR mouth), and impact/tilt water splashes. |
| Office doors & counter access gates (`DoorHandle` -> `HingedDoor`, `Sportello_Accesso_DX/SX_Pivot`) *(extra navigation)* | `XRSimpleInteractable` (`DoorHandle` + `HingedDoor`) | Extra navigation between rooms and behind the counter (not counted among the required non-door interactions): selecting swings the door open or closed (`±82°` non-clipping swing and handle-only hover highlight on `Mat_Bancone_Maniglia` for the counter gates). |

### Notes for the reviewer
- Open `Assets/Scenes/A3-Interaction.unity` and press **Play**. `A2-Environment` and `A2-Lighting` load automatically and the scene starts in **VR + XR Interaction Simulator** mode (no headset needed).
- Press **`F1`** (or **X** on an Xbox controller) to switch between **VR Simulator** and **Desktop FPS** mode while keeping the same player position and look direction.
- **Xbox controller (VR Simulator):** Left Stick = Move, Right Stick = Turn, **LT / RT** = Left / Right Select & Grab, **LB / RB** = Activate / UI Press, hold **L3 / R3 + Stick** = rotate Left / Right hand, **D-Pad Up / Down** = pitch camera, **Y** = reset hands, **A** = Jump / Stand up from chair, **X** = switch VR / Desktop.
- **Desktop FPS (`F1`):** `WASD` + Mouse look, `E` / Left-Click = Interact / Grab, `E` / Right-Click = Place / Drop, `G` / Left-Click = Throw.
- **Safe PIN:** `1234` then `✓`, then rotate the handle to open the door.

## Assignment 4: Responsive Feedback

**Scene to open:** `Assets/Scenes/A4-Feedback.unity`  
**Built on:** A3 scene (`A4-Feedback.unity` automatically loads `A3-Interaction`, `A2-Environment`, and `A2-Lighting`), adding 3D spatialized audio on every interaction, physics collision sound, a full Audio Mixer soundscape, and visual polish.

### Audio on interactions
| Interaction (object) | Sound | Mixer group |
| --- | --- | --- |
| 10 numbered parcels (`Parcel_067_Palla` .. `Parcel_940_Prisma`, warehouse) | Cardboard grab, release, and velocity-scaled collision thud (`caduta_pacco.mp3`, `1.5 s` cooldown, `> 1.8 m/s`) | `SFX` |
| `nastro_trasportatore` (`ConveyorController`, `ConveyorButton`) | Power button click (`heavy_plastic_switch_press.wav`) and looping roller sound with smooth spin-up/spin-down volume & pitch fade (`roller_conveyor.wav`) | `SFX` |
| `Scaffale` / `Scaffale (1)` (`ParcelShelfSocket`, `Shelf_Audio`) | Metal rack parcel placement hit (`box_slide_metal_rack_place.wav`) | `SFX` |
| `DeskAloe` (counter plant) | Ceramic pot pickup and velocity-scaled impact sound | `SFX` |
| `sedia_cafe1`-`4`, `Sedia_capo`, `Sedia_Operatore_1`-`4_Pivot` (Chairs) | Chair squeak on sitting down and standing up | `SFX` |
| `bancone` (`Sportello3_Cassettiera_DX/SX`) & `Scrivania_capo` | Drawer slide open and close sound | `SFX` |
| `Safe_Wall_Body` (`SafePuzzleController`) | Keypad beep, PIN accepted chime, PIN/locked error beep, handle turn & re-lock click, safe door open & close | `SFX` |
| `distributore_caffe_v2` (`CoffeeMachineController`, `CoffeeCup`, `CupSpillEffect`) | Button press beep, cup drop/release/impact, coffee brewing, ready chime, error beep (`TAKE CUP`), drinking sip, liquid splash on impact/spill | `SFX` |
| `water_dispenser` (`WaterDispenserController`, `WaterCup`, `CupSpillEffect`) | Tap lever click, looping water pouring (trimmed & normalized), cup pickup/drop/impact, drinking sip, liquid splash on overflow/impact/spill | `SFX` |
| Office doors & counter access gates (`Door`, `Door.001`, `Sportello_Accesso_DX/SX_Pivot`) | Door open and close sound | `SFX` |
| Entrance sliding door (`Window.R.005`) | Automatic sliding glass door sound | `SFX` |
| Player locomotion (`PlayerFootsteps`) | Wood footstep loop paced to movement speed | `SFX` |

### Physics behavior
- **What it is:** Dynamic rigidbody grabbing, dropping, throwing, falling, velocity-scaled collision impacts, roller conveyor transport, and reactive PVC strip curtain deflection.
- **Where it lives:** The 10 numbered parcel prefabs (`Assets/Prefab/Parcels/`), `nastro_trasportatore`, and `DeskAloe` (counter) in `Assets/Scenes/A2-Environment.unity`.
- **Linked to an interaction?** Yes - linked to the VR (`XRGrabInteractable`) and Desktop (`DesktopRaycaster` + `GrabbablePhysicsObject`) grab/drop/throw interaction, the conveyor power button (`ConveyorController`), and the numbered sorting shelves (`ParcelShelfSocket`).
- **How to see it:** Turn on the conveyor in the warehouse to watch parcels push through the PVC curtain and roll forward, grab a parcel or `DeskAloe` on the counter, then sort it onto its matching shelf tier or throw it (`LT/RT` in VR; `E` / Left-Click to grab, `G` / Left-Click to throw, `E` / Right-Click to drop in Desktop mode).

### Sequenced animation (at least two chained steps)
- **What it is:** Multi-step PIN safe unlocking and opening sequence (plus reverse closing and re-locking).
- **Steps, in order:**
  1. Enter the PIN (`1234`) and press `✓` on `Safe_Numpad_Panel` - the LCD switches to green `OPEN`, plays the chime, and unlocks the handle.
  2. Rotate `Safe_Rotary_Handle` past the unlock threshold - plays the latch click and releases the door.
  3. `Safe_Door` swings open smoothly while playing the safe door sound (selecting the open door closes it, then turning the handle back re-locks it).
- **Built with:** Code-driven state machine (`SafeController`, `SafeRotaryHandle`, `SafeDoorInteractable`).
- **Linked to an interaction?** Yes - linked to the safe keypad, rotary handle, and door interactions.
- **How to see it:** Go to the back office, enter `1234` + `✓` on `Safe_Wall_Body`, then turn `Safe_Rotary_Handle` to watch the handle rotate and `Safe_Door` swing open.

### Soundscape
- **Audio Mixer asset:** `Assets/Audio/AudioMixer.mixer`
- **Groups:** `Master` -> `Soundtrack`, `SFX`, `EnvironmentEffects`, `Voice`.
- **Ambience:** Continuous office room tone (`room_tone_office.mp3` on `EnvironmentEffects`) and soft elevator background music (`office_background_music.mp3` on `Soundtrack`), plus three room `AudioReverbZone`s (`ReverbZone_MainHall`, `ReverbZone_BossOffice`, `ReverbZone_Warehouse`) and `DoorLowPassOcclusion` behind closed doors.
- **Object sound effects (beyond interactions):** `distributore_caffe_v2` (coffee machine) plays a 3D spatialized compressor hum (`vending_machine_compressor.mp3` on `EnvironmentEffects`) when standing nearby.
- **Snapshots (optional):** `MainHall` (start), `BossOffice`, and `Warehouse`, blended automatically via `AudioZoneTrigger` as the player moves between rooms.

### Notes for the reviewer
- Double-click **`Assets/Scenes/A4-Feedback.unity`** and press **Play** (no manual steps required; all scenes are in Build Settings).
- Headphones are recommended for **Meta XR Audio** 3D spatialization.
- Controls are the same as A3 (`F1` or Xbox **X** switches VR / Desktop; Safe PIN is `1234` + `✓`).
- Press **`O`** in Desktop mode to toggle the cartoon outline filter on/off.
- Full audio credits and licenses are in [`Assets/Audio/CREDITS.md`](Assets/Audio/CREDITS.md).
