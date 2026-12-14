# KyCollab for Unity 2022.3 LTS

Install Git, then open **Window → Package Manager → + → Add package from git URL** and paste

    https://github.com/kyxissilly-dev/KyCollab.git

## Automatic imports and scene switching in 0.6.1

Update both editors. After connecting, open **Tools → KyCollab → Users**. Enable **Sync assets with trusted collaborators**, then **Auto-import code and scenes in this room** on each computer that should receive files automatically. Everyone in the room can send scripts that Unity may run on your computer. Use this only with people you trust.

The switch covers pending and new C# scripts, assembly definitions, assembly references and saved scene files. Related arrivals are grouped for compilation. Your choice survives reconnects, script reloads and Play Mode. Leaving the room or disabling asset sync clears it. Manual review remains available with the switch off. Initial project downloads and copy replacement keep their separate prompts.

Opening or closing a map affects only your Hierarchy. Open the same saved scene to collaborate. Previously received changes for a closed scene wait until you open it. Deliberately opened additive scenes can still be edited together. Cross-scene reparenting and automatic scene moves are excluded. Existing open scenes are never replaced by file imports. A mismatched scene GUID pauses sync for that path. This update leaves existing additive layouts untouched.

## Play Mode

Install the same revision on both editors. Press Play normally. KyCollab first checks the scene and waits for the relay to acknowledge outstanding edits. If a transfer is still busy after 15 seconds, finish syncing and press Play again. An editor still joining the room must finish joining first.

During Play, KyCollab disconnects that editor from the room. Other editors stay live. Runtime spawns, moves and deletes stay local. Stop Play to reconnect automatically and apply the latest room state. Wait for **Connected** before editing. The relay keeps an empty room for 30 minutes, so keep an editor connected during longer tests. The KyCollab undo history resets on reconnect. Play isolation does not roll back disk writes by game code or third-party plugins.

Scene scans and snapshot processing run in short passes. The KyCollab window shows pending changes. A single Unity asset import, large serialized component or prefab instantiation can still take longer than the time budget.

## Host

Save your scene. Open **Tools → KyCollab → Host**. Sign in or create an account first. The top line shows your username. Choose a room password. Check **Share project when the room opens**, then **Start session**. Wait for **Project shared** before sending the code. **Scene only** means there is no downloadable project yet. Use **Share project** to publish it. Connection activity shows recent authenticated requests, downloads, joins and departures. Your project goes to the KyCollab relay at kycollab.kyxissilly.dev. Only the plugin is published on GitHub.

Sharing sends a snapshot of Assets, Packages and ProjectSettings including scripts and metadata to authenticated room members. Review private data and licensing first. Hidden files, symlinks, common key files and generated caches are excluded. Remove credentials from source and settings yourself. Use registry or Git dependencies instead of local file references. Limit 12 GiB, 150,000 files. Rooms expire after 30 minutes empty. The server caches compressed blocks separately for each host for seven days after last use. A new session still needs the host to publish its snapshot. Save with Ctrl+S on both sides before leaving. Sign back in with the same accounts, then host and share the new code. The plugin remembers the sharing toggle for that project. This is not backup storage.

## Join

Install KyCollab in a blank project using the same Unity version. In **Tools → KyCollab → Join**, sign in, enter the code and optional room password, then press **Join session**. A matching active scene joins directly. KyCollab looks for a previously downloaded copy under Documents/KyCollab by the host account, scene path and scene GUID, even when the code changes. If found, it checks the shared snapshot and downloads only missing or changed blocks. Otherwise it creates a fresh copy. Wait for **Project shared** before joining to pick up saved file changes. Review the files before opening. **Open project and join** launches the fresh copy. Only approve trusted projects. Unity imports packages and can execute scripts and plugins. If sign-in expires, sign in again and enter the code. Verified download blocks in the local KyCollab cache are reused across starter projects. Updates are staged separately. Approve **Update copy and join** to apply the changes. Replaced files go into Library/KyCollabBackups. Unchanged host files retain local edits. A conflict prompts before replacing your local version. New changes to a shared scene are still authoritative when joining live.

## Recover a missing script or menu

Enable **Sync assets with trusted collaborators** in **Tools → KyCollab → Users** on both computers. If an Inspector component or a custom menu is missing, choose **Check shared scripts** on the computer missing files. This checks the room copy again, including previously skipped code. Unchanged local files are ignored.

If files are missing from the room, select the object in the Hierarchy on the computer with the working component. In **Users** choose **Send selected scripts**, check the file list and confirm. With auto-import off, the recipient reviews and imports the related scripts together under the session code. Both this button and **Assets → KyCollab → Send selected files and dependencies** can resend identical files. Wait for compilation and reconnection. Check the first red Console error if a menu is still missing. Removing the component is unnecessary.

## What syncs

Update **both editors** before starting a new room. In **Tools → KyCollab → Users**, turn on **Sync assets with trusted collaborators** on both sides for files and scripts. The window shows the version, pending code reviews, missing component names, queued files and waiting references. Each editor uses its own project folder.

| Changes | Transfer |
| --- | --- |
| Scene hierarchy, names, activation, tag and layer assignments, static flags, parenting, order, transforms, RectTransforms | Live in saved scenes |
| Add or remove components, UI, TMP, cameras, lights, renderers, colliders, custom scripts, event bindings | Live through Unity serialized fields |
| Numbers, vectors, colors, arrays, nested lists, object references, curves, gradients, exposed references and ordinary serializable managed types | Per-field changes. Array sizes and managed types apply before children. Both editors need compatible types. |
| Built-in shapes and ProBuilder | Primitive recreation and editable ProBuilder geometry. Use the same ProBuilder version on both sides. Limit 8 MiB per geometry edit. |
| Prefabs, imported models and additive scenes | Wait for missing sources and parents. Import files to resume pending changes. New saved scenes follow your room import setting. Open scenes are never replaced by a file import. |
| Active scene environment | Fog, ambient colors and intensity, skybox, sun, reflection settings, and lighting settings and data asset assignments. Select the same active scene to apply waiting settings. |
| Materials, terrain data, ScriptableObjects, textures, meshes, models, shaders, VFX graphs, fonts, UI Toolkit files, input actions, audio, video, animation clips, controllers, timelines, mixers and data files | On save or import with metadata. **Auto-save edited data assets** optionally saves dirty materials, clips, controllers and supported data assets after one idle second. |
| Light baking | At bake completion, queue saved lighting data and dependencies, including lightmaps and shadow masks. This does not distribute the bake. Matching results depend on asset size, scene IDs, pipeline and import settings. |
| ProjectSettings, package dependencies, binaries and files above the live limit | Host saves and uses **Refresh shared copy**. Use the updated shared copy for the next room. |

### New scripts and missing components

Adding a custom component offers its source under Assets and local assembly definition. Small source folders with up to 24 scripts include sibling helpers and inspectors, including scripts in subfolders. Review what is in those folders before enabling sync. With auto-import off, C#, assembly definitions, assembly references and scene files require explicit review. Open **Users → Review incoming files** and inspect each file. Use **Review and import all** for related files that need to compile together. Unity recompiles, KyCollab reconnects and the room replays component fields.

If a dependency is outside the folder, select the source folder or asset in the Project window and use **Assets → KyCollab → Send selected files and dependencies**. Unity cannot infer every C# dependency. Fix any red Console errors, install missing packages in both editors and use **Retry missing components** if needed. No manual copying of DLLs is required for ordinary custom scripts.

### Limits and recovery

The live limit is 48 MiB per file including metadata. Above 8 MiB, transfers use 2 MiB pieces and SHA-256 verification. Uploads stop at 80 MiB of estimated total room state to leave space for edits in the 96 MiB relay. If a file is too large or the room fills, save, refresh the shared copy and use a fresh room. The project snapshot has a separate 12 GiB limit. File changes are whole-file replacements. Originals go under Library/KyCollabBackups. File deletes, moves and GUID conflicts require reconciliation. The file types are listed in Editor/Assets.cs.

The relay orders writes per property. **Undo mine** and **Redo mine** cover acknowledged property, transform and parent/order changes. They do not reverse file imports, deletions or complex structural operations. Save before leaving. A relay restart ends rooms. Avoid editing while disconnected.

Editor-only plugin. Nonserialized state, runtime-only changes, generated meshes outside ProBuilder, cyclic or shared managed object graphs, some native fields, and complex nested prefab structural overrides can diverge. Third-party package data outside Unity serialization needs matching packages and saved files. Use version control for project recovery.

### Tested in Unity 2022.3.62f3

Play tests cover both host and guest, default reloads, disabled domain reload, disabled scene and domain reload together, same-frame edits before Play, and peer edits while playing. Earlier two-editor tests with separate projects verified late join, nested list and managed-type edits, gradients, references, fog, ambient intensity, undo and redo, reconnect, PNG and JSON imports, a previously absent prefab and additive scene, and deletion. Another pair started without a component script or its helper on the guest. Automatic discovery, batch approval, a real domain reload, field recovery and a SHA-256 checked 9 MiB asset passed. The 0.6.1 tests used an isolated editor to compile incoming code twice, verify cancellation and room scoping, and check scene filtering with simulated records. The updated scene behavior has not been exercised across two physical machines.
