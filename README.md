# Project Name

> **VR Course - Politecnico di Torino (Group 05)**

## Internal Project Name
`Sportello 3` <!-- Or your team's chosen project code name -->

## Synopsis
A low-poly cartoon post office simulation game where you single-handedly run Counter 3, manage stressful daily tasks, and learn empathy from the other side of the glass.

## Documents
- [A0 Working Document](https://docs.google.com/document/d/1J_Vj0ssz6_BSogGdFrTCUpvoGugs84Q9o7FkACSTDjw/edit?usp=sharing) <!-- Replace with your actual A0 Google Doc / PDF link -->

## Generated Assets
Some 3D models and materials were generated using scripts written with AI tools (Gemini and Claude).

**Generated models:**
- Ticket dispenser
- Printer
- Drawers
- Coffee machine
- Chairs
- Wall texture

## Assignment 3: Interaction

**Scene to open:** `Assets/Scenes/A3-Interaction.unity`
**Setup:** `A3-Interaction.unity` automatically loads `A2-Environment` and `A2-Lighting` additively on Play via `A3SceneLoader` (all enabled in Build Settings).
**Project type:** VR (with Desktop first-person fallback)

### Four decisions
- **Sensor:** XR Interaction Toolkit `NearFarInteractor` (direct near grab + far raycast) in VR, paired with a center-screen `Physics.Raycast` (`DesktopRaycaster`) in Desktop mode, so the player can target both close props and mid-range furniture cleanly without overlapping trigger volumes.
- **Signifier:** 3D hover highlight via `MaterialPropertyBlock` tint/emission in `InteractableBase` (shared by VR XRI hover and Desktop raycast), plus `[   ]` crosshair brackets on Desktop, appearing exclusively on `Interactable` objects while targeted.
- **Contract:** Shared `Interactable` interface with an abstract `InteractableBase` base class (`Assets/Scripts/Interactable.cs`, `Assets/Scripts/InteractableBase.cs`) that auto-binds `XRBaseInteractable` hover/select events and decouples sensing from concrete object reactions.
- **Feedback:** Each reaction is visually self-confirming (picking up/tossing the physics parcel box, smoothly sliding cabinet drawers, seating the player rig with head-yaw limits, live safe LCD digits/status tints with rotary handle & door swing, and swinging hinged doors), with optional audio clip slots on `InteractableBase` and concrete scripts.

### XR Interaction Toolkit interactions
| Object | Interaction used | What happens |
| --- | --- | --- |
| `pacchispessore` (Parcel box) | `XRGrabInteractable` (`GrabbablePhysicsObject`, Dynamic Attach + Velocity Tracking) | Physically grab the parcel from its current side/pose, carry it, place it on counters/shelves, or throw/toss it with physics (`E` / Left-Click to grab, `E` / Right-Click to place, `G` / Left-Click to toss on Desktop). |
| `Sedia_Op` (×4), `sedia_cafe1`–`4`, `Sedia_capo` (Chairs) | `XRSimpleInteractable` (`ChairSeat`) | Seats the player rig on the chair aligned to its forward direction, lowers eye height, clamps seated head yaw to `-90°..+90°` on Desktop, and stands back up at a collision-checked clear exit (`WASD` / `Space` or re-selecting). |
| `cassettiera_chiusa` (`Cassetto_1`, `Cassetto_2`, `Cassetto_3`) | `XRSimpleInteractable` (`CabinetDrawerController` + `CabinetDrawer`) | Automatically groups each drawer's meshes/handles under its pivot and smoothly toggles each drawer open or closed along the cabinet's outward axis. |
| `Safe_Wall_Body` (`Safe_Numpad_Panel`, `Safe_Rotary_Handle`, `Safe_Door`) | `XRSimpleInteractable` (`SafeController`, `SafeKeypadButton`, `SafeRotaryHandle`, `SafeDoorInteractable`) | Interactive PIN safe puzzle: press individual 0–9 / `✕` / `✓` keypad buttons with live World Space TMP LCD feedback and red/green emissive status (`ERR` / `OPEN`), unlock with PIN `1234` + `✓`, grab & rotate `Safe_Rotary_Handle` past the threshold to swing `Safe_Door` open, then click `Safe_Door` to close it and rotate the handle back to re-lock. |
| Office door handles (`DoorHandle`) | `XRSimpleInteractable` (`DoorHandle` -> `HingedDoor`) | Additional environment interaction: interacting with a door handle smoothly swings the attached hinged door open or closed (only the handle is interactable, not the panel). |

### Notes for the reviewer
- Open `Assets/Scenes/A3-Interaction.unity` and press **Play**: `A3SceneLoader` automatically loads `A2-Environment` and `A2-Lighting` additively with no manual steps.
- Press **`F1`** at any time to toggle between **Desktop FPS mode** (starts active by default via `RigSwitcher`: `WASD` + mouse look, `E` or Left-Click to interact) and **VR + XR Interaction Simulator mode** (works in the Editor without a headset).
- The two `XRSimulatedController` haptic capability warnings logged by `XRInteractionManager` in Simulator mode are standard Unity XRI Editor notices with no impact on functionality.
