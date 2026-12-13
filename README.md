# KyCollab for Unity 2022.3 LTS

Install Git, then open **Window → Package Manager → + → Add package from git URL** and paste

    https://github.com/kyxissilly-dev/KyCollab.git

## Host

Save your scene. Open **Tools → KyCollab → Host**. Sign in or create an account first. The top line shows your username. Choose a room password. Check **Share project when the room opens**, then **Start session**. Wait for **Project shared** before sending the code. **Scene only** means there is no downloadable project yet. Use **Share project** to publish it. Connection activity shows recent authenticated requests, downloads, joins and departures. Your project goes to the KyCollab relay at kycollab.kyxissilly.dev. Only the plugin is published on GitHub.

Sharing sends a snapshot of Assets, Packages and ProjectSettings including scripts and metadata to authenticated room members. Review private data and licensing first. Hidden files, symlinks, common key files and generated caches are excluded. Remove credentials from source and settings yourself. Use registry or Git dependencies instead of local file references. Limit 12 GiB, 150,000 files. Rooms expire after 30 minutes empty. The server caches compressed blocks separately for each host for seven days after last use. A new session still needs the host to publish its snapshot. Save with Ctrl+S on both sides before leaving. Sign back in with the same accounts, then host and share the new code. The plugin remembers the sharing toggle for that project. This is not backup storage.

## Join

Install KyCollab in a blank project using the same Unity version. In **Tools → KyCollab → Join**, sign in, enter the code and optional room password, then press **Join session**. A matching active scene joins directly. KyCollab looks for a previously downloaded copy under Documents/KyCollab by the host account, scene path and scene GUID, even when the code changes. If found, it checks the shared snapshot and downloads only missing or changed blocks. Otherwise it creates a fresh copy. Wait for **Project shared** before joining to pick up saved file changes. Review the files before opening. **Open project and join** launches the fresh copy. Only approve trusted projects. Unity imports packages and can execute scripts and plugins. If sign-in expires, sign in again and enter the code. Verified download blocks in the local KyCollab cache are reused across starter projects. Updates are staged separately. Approve **Update copy and join** to apply the changes. Replaced files go into Library/KyCollabBackups. Unchanged host files retain local edits. A conflict prompts before replacing your local version. New changes to a shared scene are still authoritative when joining live.

## Geometry in 0.4.0

Update both editors to the same KyCollab version. For ProBuilder, install the same ProBuilder version on both sides (tested on 5.2.4). Built-in primitives carry a shape hint. ProBuilder sends editable geometry and rebuilds the local mesh and collider. Geometry changes are atomic per mesh and capped at 8 MiB per edit. Existing broken objects are not automatically recovered from previous rooms.

## During editing

Use **Users** for presence and your own undo history. Ordinary scene edits stream live. Enable trusted asset sync on both sides for supported imported assets up to 8 MiB. Scripts require approval. The initial project snapshot is separate from live edits. Refresh it manually for new joiners. Never share the same working directory between two Unity editors.

Alpha limitations include complex prefab changes, project-specific dependencies, large scenes, unsupported serialized fields and structural undo. Keep version control. Save work before leaving. A relay restart ends rooms.
