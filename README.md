# Zhijian HD2 Mod Manager · English Edition 1.0.0

An unofficial, offline Windows desktop app for managing HELLDIVERS 2 patch mods. The manager does not download mods or include game files.

## Start here

1. Close HELLDIVERS 2 and any other mod manager. If another manager deployed patches, use that manager to remove its own deployment first.
2. Extract the entire ZIP to a writable folder outside the game and your mod library. Keep ZhijianModManager.exe.config next to ZhijianModManager.exe. Run the EXE directly.
3. Check the path below the title. Select game folder should point to the folder containing bin\helldivers2.exe and data.
4. Choose Import to add archives or one mod folder. Use Sync folder to scan a collection of extracted mods. Sync adds references to those folders, so leave the source files in place.
5. Enable the mods you want. Right-click for install options, order, notes, tags or covers. Use Tools to review conflicts and check known Lua dependencies.
6. Select Preview deployment. Read the proposed file changes and warnings before confirming. Use Tools > Launch game when finished.

## Requirements

- Windows 10 or 11 x64 with .NET Framework 4.8 or later and the Steam version of HELLDIVERS 2.
- A game drive that supports hard links, preferably NTFS. The source library can be on a different local drive. Allow space on the game drive for a cache of unique patch files.
- ZIP works without additional software. For RAR and 7Z, install 7-Zip in its default Program Files location. Some mods have additional requirements specified by their authors.

## Library and profiles

The English and Chinese builds use the same settings, mod list, profiles and deployment records. Close one before opening the other. The default settings folder is %LOCALAPPDATA%\至简MOD管理器. Older installs may use HD2ModQuickDeployOffline instead. Back up this folder and any external mod folders before upgrading.

Profiles save enabled states, order, install choices and the designated loader. Loading a profile does not change game files until you deploy. Mods added since a profile was saved are disabled when you load it. Before last switch restores the previous list settings. Profiles share notes, covers and source files.

Enable all and Disable all affect the visible list. Ctrl-click or Shift-click to select specific mods for Batch actions. Drag individual entries to change the order. Use Tools > Set library folder for future imports, then Move existing mods to this library to migrate managed copies.

## Removing mods and recovering

- Uninstall removes one deployed mod immediately and retains its library files. Remove deployed mods previews removal of all managed patches while keeping your library settings.
- Remove from list only removes the entry. Recycle local copy moves a managed extraction into a recovery folder. Permanently delete mod files deletes the entire selected source folder, including unrelated files inside it. Check the path carefully.
- Before removing the manager, remove its deployed mods. Exit the app and delete the extracted program folder. Keep your library if you plan to return.
- If a deployment is interrupted, close the game and choose Preview deployment to review recovery. Keep the game's data\.zhijian workspace intact. If external changes are reported, inspect Tools > View external patches before proceeding.
- The previous library save is kept as library.json.previous. This is a settings backup only.

## Limits

Conflict reports compare readable resources in selected mod patches. They cannot predict every in-game interaction. Automatic categories are estimates. Lua checks look for known MDL3 and HD2 Data Hub components and do not verify versions. Follow each author's instructions. Use only mods you trust.

The app interface is English. Author-supplied names, options and descriptions, user tags, existing notes and native Windows dialogs may use other languages.

## Source and credits

English edition based on Zhijian HD2 1.0.0 and Quick Deploy offline 0.27.0 (upstream commit 5dcad06155ad76a0ec81f4b2557ab3b94b3d8d38). See LICENSE for the MIT code license and upstream copyright notice. Artwork, icons, animation and game trademarks belong to their respective owners. No independent rights to third-party assets are granted here.

Project and issue tracker: https://github.com/13166283252/Zhijian-Helldivers2
For a bug report, include the English build version, Windows version, steps and exact error. Redact account details and personal paths.

Source package: build QuickDeploy.csproj on Windows using the .NET SDK and .NET Framework 4.8 reference assemblies. Run dotnet build QuickDeploy.csproj -c Release. Output is in bin\Release\net48. To run isolated tests, pass --self-test followed by the path to an existing empty local directory and inspect result.txt.
