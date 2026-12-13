# KyCollab for Unity 2022.3 LTS

Install Git, then open **Window → Package Manager → + → Add package from git URL** and paste

    https://github.com/kyxissilly-dev/KyCollab.git

## Host

Save your scene. Open **Tools → KyCollab → Host**. Create an account on first use. Choose a room password. Check **Share project automatically on host**, then **Start session**. Wait for **Project shared** before sending the code. Your project goes to the KyCollab relay at kycollab.kyxissilly.dev. Only the plugin is published on GitHub.

Sharing sends a snapshot of Assets, Packages and ProjectSettings including scripts and metadata to authenticated room members. Review private data and licensing first. Hidden files, symlinks, common key files and generated caches are excluded. Remove credentials from source and settings yourself. Use registry or Git dependencies instead of local file references. Limit 12 GiB, 150,000 files. Stored snapshots expire after a room becomes inactive. This is not backup storage.

## Join

Install KyCollab in a blank project using the same Unity version. In **Tools → KyCollab → Join**, enter your own account, code and room password. Click **Download host project**, choose a parent folder outside your current project and review the files. **Open project and join** launches the fresh copy. Only approve trusted projects. Unity imports packages and can execute scripts and plugins. If sign-in expires, use **Join existing copy**. Verified download blocks inside the starter project's Library are reused on retry.

## During editing

Use **Users** for presence and your own undo history. Ordinary scene edits stream live. Enable trusted asset sync on both sides for supported imported assets up to 8 MiB. Scripts require approval. The initial project snapshot is separate from live edits. Refresh it manually for new joiners. Never share the same working directory between two Unity editors.

Alpha limitations include complex prefab changes, project-specific dependencies, large scenes, unsupported serialized fields and structural undo. Keep version control. Save work before leaving. A relay restart ends rooms.
