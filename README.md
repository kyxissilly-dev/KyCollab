# KyCollab for Unity 2022.3 LTS

Install Git, then open **Window → Package Manager → + → Add package from git URL** and paste

    https://github.com/kyxissilly-dev/KyCollab.git

## Host

Save your scene. Open **Tools → KyCollab → Host**. Sign in or create an account first. The top line shows your username. Choose a room password. Check **Share project when the room opens**, then **Start session**. Wait for **Project shared** before sending the code. **Scene only** means there is no downloadable project yet. Use **Share project** to publish it. Connection activity shows recent authenticated requests, downloads, joins and departures. Your project goes to the KyCollab relay at kycollab.kyxissilly.dev. Only the plugin is published on GitHub.

Sharing sends a snapshot of Assets, Packages and ProjectSettings including scripts and metadata to authenticated room members. Review private data and licensing first. Hidden files, symlinks, common key files and generated caches are excluded. Remove credentials from source and settings yourself. Use registry or Git dependencies instead of local file references. Limit 12 GiB, 150,000 files. Stored snapshots expire after a room becomes inactive. This is not backup storage.

## Join

Install KyCollab in a blank project using the same Unity version. In **Tools → KyCollab → Join**, sign in, enter the code and optional room password, then press **Join session**. A matching active scene joins directly. Otherwise KyCollab downloads a fresh copy into Documents/KyCollab. Review the files before opening. **Open project and join** launches the fresh copy. Only approve trusted projects. Unity imports packages and can execute scripts and plugins. If sign-in expires, sign in again and enter the code. Verified download blocks inside the starter project's Library are reused on retry.

## During editing

Use **Users** for presence and your own undo history. Ordinary scene edits stream live. Enable trusted asset sync on both sides for supported imported assets up to 8 MiB. Scripts require approval. The initial project snapshot is separate from live edits. Refresh it manually for new joiners. Never share the same working directory between two Unity editors.

Alpha limitations include complex prefab changes, project-specific dependencies, large scenes, unsupported serialized fields and structural undo. Keep version control. Save work before leaving. A relay restart ends rooms.
