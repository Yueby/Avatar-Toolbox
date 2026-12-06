# ◆ Avatar Toolbox

A collection of editor tools for VRChat avatar creators — clothes management, material presets, component transfer, PhysBone utilities and more.

## Requirements

| Dependency | Version |
| --- | --- |
| Unity | 2022.3.22f1 or higher |
| `com.vrchat.avatars` | >= 3.6.0 |
| `nadena.dev.modular-avatar` | >= 1.9.13 |
| `yueby.tools.editor-core` | >= 1.0.0 |

## Installation

**Via VCC / ALCOM (recommended)**

Add the listing repository, then install **Avatar Toolbox**:

```
https://yueby.github.io/vpm-listing/index.json
```

VPM resolves the dependencies listed above automatically.

**Via Unity Package Manager (git URL)**

1. `Window > Package Manager`
2. Click `+` → `Add package from git URL…`
3. Enter `https://github.com/Yueby/Avatar-Toolbox.git`

A git URL does **not** resolve `vpmDependencies`, so install the three packages from the table above first, otherwise the tools will fail to compile.

**Manual**

Clone the repository into your project's `Packages/` folder, or use `Add package from disk…` and select the `package.json`.

## Tools

Tools are grouped under `Tools/YuebyTools/` by purpose (`Avatar`, `PhysBone`, `Mesh & Animation`, `Utils`); the remaining entries are on the `GameObject` and component context menus.

### Avatar — `Tools/YuebyTools/Avatar/`

| Tool | What it does |
| --- | --- |
| **Clothes Manager** | Build clothes configurations with category/menu structure, thumbnail capture, parameter drivers, and per-config BlendShape/material parameters. |
| **DressingTool** | Fit an outfit onto an avatar — validates naming, armature and duplicate-object conflicts before applying. |
| **Remove Clothes** | Remove a garment and clean up its related objects. |
| **WorldSpaceConstraint** | Keep an item fixed in world space via parented constraints and generated animations. |
| **Component Transfer** | Move components from one avatar to another with automatic bone mapping. Plugins: PhysBone, Material, BlendShape, Constraint, ParticleSystem, Active state, Animator, Modular Avatar. |
| **Rename Object** | Rename selected objects by adding text or replacing a keyword. |
| **Change Style (VRC Expressions Inspector)** | Switch the look of the VRChat expressions inspector. |

Custom inspectors for `VRCExpressionsMenu` and `VRCExpressionParameters` are included.

### PhysBone — `Tools/YuebyTools/PhysBone/`

| Tool | What it does |
| --- | --- |
| **PhysBone Check** | Scan selected objects (or the armature) for PhysBone configuration problems and list them by tag. |
| **PhysBone Extractor** | Pull PhysBones, colliders and senders out into a standalone hierarchy. |

### Mesh & Animation — `Tools/YuebyTools/Mesh & Animation/`

| Tool | What it does |
| --- | --- |
| **Material Preset** | Create, preview and apply material presets per renderer slot. Snapshots are applied strictly by slot index. |
| **Sync BlendShapes** | Sync BlendShape weights between an animation clip and a mesh, or between two meshes. |
| **Sync Bone Transform** | Copy a transform from a source bone to a target bone, in local or world space. |
| **BlendShape Animation Preview** | Preview BlendShape animation clips directly in the scene view. |

### Utils — `Tools/YuebyTools/Utils/`

| Tool | What it does |
| --- | --- |
| **Follow SceneView Camera** | Make an object follow the scene view camera (`Ctrl+Alt+X`). |

### GameObject / Context menu

| Entry | What it does |
| --- | --- |
| `GameObject/YuebyTools/Item Toggler (…)` | Create a lilycalInventory item toggler — single, multiple, or root-only. Requires lilycalInventory. |
| `GameObject/YuebyTools/BlendShapesToAnimationClip` | Turn the current BlendShape values into an animation clip. |
| `GameObject/YuebyTools/PhysBone Extractor` | Same as the window, from the context menu. |
| `CONTEXT/SkinnedMeshRenderer/YuebyTools/Set Bounds To One` | Reset the renderer's local bounds. |
| `CONTEXT/SkinnedMeshRenderer/YuebyTools/Set BlendShapes To Zero` | Zero every BlendShape weight. |
| `CONTEXT/SkinnedMeshRenderer/YuebyTools/Create Animation Clip` | Create a clip from the renderer's current BlendShapes. |

## Localization

Clothes Manager, DressingTool, WorldSpaceConstraint and both VRChat expressions editors ship with 中文 and English text.

## Repository Layout

```
yueby.tools.avatar-toolbox/
├── Editor/
│   ├── Assets/          # Icons, prefabs, animations used by the tools
│   └── Scripts/         # Editor-only code (asmdef: *.Editor)
├── Runtime/
│   └── Scripts/         # Components and ScriptableObjects (asmdef: *.Runtime)
└── package.json         # UPM/VPM manifest
```

## License

MIT — see [LICENSE](LICENSE).
