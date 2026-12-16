# AC DAT Studio

AC DAT Studio is a Windows editor for Asheron’s Call DAT assets. It includes a 3D asset library, armor and item painting with editable layers, a rigid-part keyframe editor, and tools for palette, texture, particle, and attachment editing.

## Build and run

Install the .NET 8 SDK with Windows Desktop support, then build and run from the repository root.

```powershell
dotnet build .\src\ACAssetTool.csproj -c Release
dotnet run --project .\src\ACAssetTool.csproj -c Release
```

In **Source & project settings**, browse to your DAT folder. Studio reads the source DATs and writes builds to separate copies. The included armor catalog is a searchable index of names and record IDs. Previews resolve the models and textures from your selected DATs.

## Edit an item or animation

- Select a setup or mesh in the asset library and choose **Paint item** to paint on the model or its textures.
- Choose **Tools → Keyframe animation → Open keyframe editor** to pose rigid parts, save a keyframe project, and bake a new animation record.

You can also launch the keyframe editor with a setup and an animation already selected. These IDs load the Human setup and Warm Hands animation when available in the chosen DATs.

```powershell
dotnet run --project .\src\ACAssetTool.csproj -c Release -- keyframe-editor "C:\Games\AsheronsCall" 02000001 030007A3
```

See [Keyframe animation](docs/keyframe-editor.md) and [Armor WorldObj catalog](docs/armor-world-catalog.md) for workflow details.

## Place armor on a character

Select a clothing table in the asset library, then choose **Tools → Armor Builder → Place armor**. Pick a body and a rigid part. Adjust position, rotation, and scale in the preview. Choose a material when you want to move one layer of a piece. Each body setup has its own transform.

Save the placement JSON with the armor project. Reopen it with **Open placement…** or pass it when you launch the editor. You can build a separate DAT set from the saved placement and a source DAT set with room for a new portal index.

```powershell
dotnet run --project .\src\ACAssetTool.csproj -c Release -- armor-placement "C:\AC\source-dats" "armor-placement.json"
dotnet run --project .\src\ACAssetTool.csproj -c Release -- armor-placement-build "C:\AC\source-dats" "armor-placement.json" "C:\AC\placed-dats"
```

## License

AC DAT Studio uses the [MIT License](LICENSE). Dependency notices are in [licenses](licenses/THIRD-PARTY-NOTICES.txt). Use your own Asheron’s Call client DATs with the editor.
