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
- **Desk aloe plant (`DeskAloe.fbx`)**: free model from [Sketchfab](https://sketchfab.com/).

### External Unity Packages & Tools
- **XR Interaction Toolkit Starter Assets & XR Interaction Simulator**: [Unity Package Manager](https://docs.unity3d.com/Packages/com.unity.xr.interaction.toolkit@3.3/manual/index.html)
- **Starter Assets - First Person Character Controller**: [Unity Asset Store](https://assetstore.unity.com/packages/3d/characters/first-person-third-person-character-controllers-196526) (used for the desktop fallback)
- **Graphy** by Tayx: [GitHub](https://github.com/Tayx94/graphy) (runtime FPS/memory monitor)
- **In-game Debug Console** by yasirkula: [GitHub](https://github.com/yasirkula/UnityIngameDebugConsole) (in-game log viewer)

### AI-Generated Models & Textures
Generated through Blender and texture scripts written with Gemini and Claude:
- Ticket dispenser (`ticket_despenser.fbx`)
- Printer (`Stampante.fbx`)
- Drawers (`cassettiera_chiusa.fbx`, `cassettiera_aperta.fbx`)
- Coffee machine (`distributore_caffe_con_bicchiere.fbx`)
- Chairs (`sedia_operatore.fbx`, `sedia_cafe_fix.fbx`, `sedia_capo.fbx`, `sedie_filafbx.fbx`)
- Wall texture (`Poste_LowPoly_*`)

## Assignment 3: Interaction

**Scene to open:** `Assets/Scenes/A3-Interaction.unity`  
**Setup:** Composition of scenes. Pressing Play in `A3-Interaction.unity` loads `A2-Environment` and `A2-Lighting` additively through `A3SceneLoader` (all three are in Build Settings, with `A2-Lighting` as the active lighting scene).  
**Project type:** VR (with a Desktop first-person fallback)

### Four decisions
- **Sensor:** `NearFarInteractor` from the XR Interaction Toolkit (near grab + far ray) on both VR hands, plus a center-screen `Physics.Raycast` (`DesktopRaycaster`) in desktop mode. Ray + near grab works for both small props and larger furniture without cluttered trigger volumes.
- **Signifier:** Hover tint and light emission applied through `MaterialPropertyBlock` in `InteractableBase` (triggered by both XRI hover and the desktop raycast), plus `[   ]` brackets around the crosshair in desktop mode. Only interactable objects show the cue.
- **Contract:** `Interactable` interface and abstract `InteractableBase` class (`Assets/Scripts/Interactable.cs`, `Assets/Scripts/InteractableBase.cs`), which hook into `XRBaseInteractable` events and keep the sensing code independent of specific object types.
- **Feedback:** Each object's movement or state change is visible on its own (picking up and throwing boxes/plants, drawers sliding out, sitting down on chairs, safe LCD text with red/green status and handle/door movement, doors swinging). `InteractableBase` and the interactable scripts also expose audio clip slots.

### XR Interaction Toolkit interactions
| Object | Interaction used | What happens |
| --- | --- | --- |
| `box` (`pacchispessore`, warehouse) & `DeskAloe` (counter plant) | `XRGrabInteractable` (`GrabbablePhysicsObject`, `Instantaneous`, `Dynamic Attach`, `FarAttachMode.Near`) | Pulls the object to your hand on grab, follows your movement, and lets you place or throw it with physics (Desktop: `E` / Left-Click to grab, `E` / Right-Click to place, `G` / Left-Click to throw). |
| `Sedia_Op` (x4), `sedia_cafe1`-`4`, `Sedia_capo` (Chairs) | `XRSimpleInteractable` (`ChairSeat`) | Moves the player onto the seat facing forward, lowers eye height, clamps desktop head yaw to `-90°..+90°`, and stands back up in a clear spot when moving/jumping (`WASD` / `Space` / Left Stick / `A` / `B`) or selecting the chair again. |
| `cassettiera_chiusa` (`Cassetto_1`, `Cassetto_2`, `Cassetto_3`) | `XRSimpleInteractable` (`CabinetDrawerController` + `CabinetDrawer`) | Groups each drawer and handle under a pivot and slides the drawer open or closed when selected. |
| `Safe_Wall_Body` (`Safe_Numpad_Panel`, `Safe_Rotary_Handle`, `Safe_Door`, back office) | `XRSimpleInteractable` (`SafeController`, `SafeKeypadButton`, `SafeRotaryHandle`, `SafeDoorInteractable`) | Working PIN safe: press the 0-9 / `✕` / `✓` keys with live World Space TMP LCD output (`ERR` / `OPEN`), unlock with **`1234`** + `✓`, turn `Safe_Rotary_Handle` past the threshold to open `Safe_Door`, then select `Safe_Door` to close it and turn the handle back to lock. |
| Office door handles (`DoorHandle` -> `HingedDoor`) *(extra navigation)* | `XRSimpleInteractable` (`DoorHandle` + `HingedDoor`) | Extra navigation between rooms (not counted among the required non-door interactions): selecting the handle swings the door open or closed. |

### Notes for the reviewer
- Open `Assets/Scenes/A3-Interaction.unity` and press **Play**. `A2-Environment` and `A2-Lighting` load automatically and the scene starts in **VR + XR Interaction Simulator** mode (no headset needed).
- Press **`F1`** (or **X** on an Xbox controller) to switch between **VR Simulator** and **Desktop FPS** mode while keeping the same player position and look direction.
- **Xbox controller (VR Simulator):** Left Stick = Move, Right Stick = Turn, **LT / RT** = Left / Right Select & Grab, **LB / RB** = Activate / UI Press, hold **L3 / R3 + Stick** = rotate Left / Right hand, **D-Pad Up / Down** = pitch camera, **Y** = reset hands, **A** = Jump / Stand up from chair, **X** = switch VR / Desktop.
- **Desktop FPS (`F1`):** `WASD` + Mouse look, `E` / Left-Click = Interact / Grab, `E` / Right-Click = Place / Drop, `G` / Left-Click = Throw.
- **Safe PIN:** `1234` then `✓`, then rotate the handle to open the door.
