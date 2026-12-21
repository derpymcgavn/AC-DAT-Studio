# AC DAT Studio

AC DAT Studio is a Windows editor for Asheron’s Call client assets. Browse native DAT records, preview models in 3D, fit armor to player bodies, paint textures, and build a separate set of DATs with your changes.

**[Download the latest Windows x64 release](https://github.com/derpymcgavn/AC-DAT-Studio/releases/latest)**

## Get started

1. Download the Windows x64 ZIP and extract the entire archive. Run `ACAssetTool.exe`. The release includes the .NET Desktop runtime.
2. Open **Source & project settings**, then browse to the folder containing your client DATs. Studio expects `client_portal.dat`, `client_highres.dat`, `client_cell_1.dat`, and `client_local_English.dat` together.
3. Use the **Asset Library** to select a setup, rigid mesh, clothing table, animation clip, or another native record. Search by hexadecimal ID. Use **Inspect** to look up record fields and **Tools** to open an editor.
4. Use **Export selected** to start a project from library records, or open an editor from **Tools** and save its project. Keep the whole project folder together so Studio can find linked textures, models, and JSON files.

Studio reads source DATs and writes builds to a new folder. Allow enough disk space for copies of all four DATs and test changes in a separate client folder.

## Features

| Tool | What you can do |
| --- | --- |
| Asset library and preview | Inspect native records and preview setups, rigid meshes, clothing, textures, palettes, and compatible animations. |
| Live armor placement | Move, rotate, and scale a rigid armor part or one material in 3D. Save independent joint-local fits for each supported player body. |
| Armor Builder | Import a Wavefront OBJ or a Meshy ZIP containing OBJ, MTL, and textures. Assign geometry to native rigid parts and review the fit in different poses. Browse existing armor for fitting and texture references. |
| Armor and item painting | Paint in the 3D and texture views with editable layers, opacity, blend modes, and undo and redo. Preview native palette and shade choices on supported armor. |
| Texture and palette tools | Retexture clothing and map PNG color regions to native dye palette ranges. |
| Keyframe animation | Pose rigid parts on a timeline, scrub or play the result, and bake a native animation to DAT copies. |
| Attachments, particles, and collision | Attach a mesh to a native part, tune particle emitters, and review or edit supported collision shapes. |
| Content Patcher | Browse supported content, review record IDs, and build separate DAT sets or shareable content packages. |
| Structured record workspace | Inspect and export individual DAT records, including world and cell records. Edit supported records in JSON and build them with their original IDs. |

Mounted riders, experimental Zefir flight, and the Riding skill require matching ACE support in game. New server items also need ACE item definitions. Test animation bindings, collision behavior, and effects in the client.

## Place armor on a character

1. Select an item under **Clothing** in the Asset Library. Open **Tools → Armor Builder → Place armor**.
2. Pick a player body, then choose the part to edit. Select **Entire part** to move all of its geometry or select a material to move that layer only. Expand **Outfit source** to preview other worn clothing with the piece.
3. **Shift-drag** to move the selection in the viewport, or type exact translation, rotation, and scale values. Drag to orbit, middle-drag to pan, and scroll to zoom. Use **Show original position** to compare the edited piece with its starting fit.
4. Switch bodies to adjust their fits independently. Choose **Save placement…** to write the fit JSON and **Open placement…** to continue later.

The editor stores the offsets relative to each attachment joint. You can apply a saved fit to a separate DAT build using the placement build command below.

## Paint, animate, or build

- **Paint an item.** Select a setup or rigid mesh and choose **Paint item** in the preview. For a fitted armor project, open the painter from **Armor Builder**. Save your layered work with the project.
- **Browse armor references.** Open **Tools → Armor Builder → Build armor**, then use **Browse armor WorldObjs**. Search by name or native ID, set a body, and inspect how the existing piece fits. [Armor WorldObj catalog guide](docs/armor-world-catalog.md)
- **Animate a setup.** Open **Tools → Keyframe animation → Open keyframe editor**. Load a setup and, optionally, a compatible clip. Pose parts, set keys, and use **Build DAT copies** to bake the animation. [Keyframe editor guide](docs/keyframe-editor.md)
- **Build an asset project.** Reopen the project in Studio and choose **Build DAT copies**. Use **Clone to unused IDs** for new assets or **Edit existing IDs in DAT copies** to keep the target IDs. Choose a new output folder. Check the build report and ID map before wiring new records into the client or server.

## Roadmap

Interior cells are the next step toward a unified DAT editing suite.

1. Preview an existing interior in 3D, with its cells, portal connections, surfaces, and static objects.
2. Edit a cell’s surface assignments and static object placement, then save those edits to a separate DAT set for testing.
3. Add room placement and portal snapping, with validation for links between cells and visibility references.

## Build from source or run from the command line

Install the .NET 8 SDK on Windows. Run the following from the repository root.

```powershell
dotnet build .\src\ACAssetTool.csproj -c Release
dotnet run --project .\src\ACAssetTool.csproj -c Release
```

Run `ACAssetTool.exe --help` from the extracted release folder to list the available commands. These examples open a saved placement and bake it to an unused output folder. The source DAT must have room for the rewritten portal index.

```powershell
.\ACAssetTool.exe armor-placement "C:\AC\source-dats" "armor-placement.json"
.\ACAssetTool.exe armor-placement-build "C:\AC\source-dats" "armor-placement.json" "C:\AC\placed-dats"
```

## License

AC DAT Studio is released under the [MIT License](LICENSE). Supply your own Asheron’s Call client DATs. [Third-party notices](licenses/THIRD-PARTY-NOTICES.txt)
