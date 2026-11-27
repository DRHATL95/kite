# Velopack and the Tauri handoff: research

Checked 2026-11-26/27 against primary sources. Velopack docs are read from the `velopack.docs` repo `master` branch,
which is not version-pinned and already mentions 1.3 features. "Unconfirmed" means no primary source was found.

## Short answers

| Question | Answer |
|---|---|
| Latest Velopack | **1.2.161** stable (2026-09-29). 1.3.39-g8d2844f is a prerelease (2026-10-17). |
| `vpk` install | `dotnet tool install -g vpk`, or `dnx vpk@<version>`. Needs the .NET SDK. Keep `vpk` and the NuGet package on the same version. |
| Windows output | `{id}-Setup.exe`, `{id}-{ver}-full.nupkg`, `{id}-{ver}-delta.nupkg`, `{id}-Portable.zip`, `releases.{channel}.json`, `assets.{channel}.json`, legacy `RELEASES`. Optional `.msi`. |
| Linux output | A self-updating `.AppImage`. No installer. |
| macOS output | `.app` bundle, signed `.pkg` installer, portable `.zip`. Must be built on macOS. |
| Package signing | **None of its own.** Updates are checked by size and SHA256/SHA1 taken from the release feed. Authenticity relies on HTTPS and OS code signing. |
| NativeAOT | The library sets `IsAotCompatible` for net8.0+. No doc page states it; treat end-to-end as unconfirmed. |
| Extra native DLLs | Whatever is in `--packDir` is shipped and the whole `current` folder is replaced on update. |
| Windows install | Per-user, `%LocalAppData%\{packId}`, no elevation. `Setup.exe --silent`, `--installto <DIR>`. |
| Cross-build | `vpk [win] pack` works from Linux. NativeAOT does not cross-compile between OSes, so the Windows exe still needs a Windows host. |
| Tauri bridge | Tauri runs the downloaded exe as `<installer> /P /UPDATE /R /ARGS <app args>` after a minisign check, then exits. |

## 1. Version, CLI, outputs

- Versions: NuGet lists `velopack` and `vpk` at 1.2.161, with 1.3.39-g8d2844f after it. GitHub marks 1.2.161 as a release (2026-09-29) and 1.3.39 as prerelease.
  Sources: <https://api.nuget.org/v3-flatcontainer/velopack/index.json>, <https://github.com/velopack/velopack/releases>.
- Install: "`dotnet tool install -g vpk`"; ".NET SDK is required to install and run `vpk`"; "use the same version of `vpk` as the Velopack package". FAQ says .NET 8 SDK or later.
  Sources: <https://docs.velopack.io/getting-started/csharp>, <https://docs.velopack.io/troubleshooting/faq>.
- Pack command: `vpk pack --packId YourAppId --packVersion 1.0.0 --packDir .\publish --mainExe yourMainApp.exe`. Versions must be 3-part SemVer2; 4-part versions are rejected.
- Output list (Windows), quoted from <https://docs.velopack.io/packaging/overview>:
  - `MyAppId-1.0.0-full.nupkg`, full release.
  - `MyAppId-1.0.0-delta.nupkg`, only when a previous release exists.
  - `MyAppId-Portable.zip`.
  - `MyAppId-Setup.exe`.
  - `releases.{channel}.json`, "used by `UpdateManager` to locate the latest applicable release".
  - `RELEASES`, legacy Squirrel file.
  - `assets.{channel}.json`, used by Velopack's deploy commands.
- Linux: "There is no setup/installer package for Linux. The program is distributed as a self-updating `.AppImage`." An icon is required. Updates download to `/var/tmp` and replace the `.AppImage`; `pkexec` is used if the file is in a privileged folder.
  Source: <https://docs.velopack.io/packaging/operating-systems/linux>.
- macOS: `.app` bundle, a signed `.pkg`, and a portable `.zip`. Signing and notarisation are required. App Sandbox is not supported.
  Source: <https://docs.velopack.io/packaging/operating-systems/macos>.
- Secrets: any option can be passed as `VPK_<OPTION>` environment variable.
  Source: <https://docs.velopack.io/packaging/overview>.

## 2. App integration

- First line of `Main`: `VelopackApp.Build().Run();` It must run before UI start-up because it handles install and update hook invocations.
- Update flow:
  ```csharp
  var mgr = new UpdateManager("https://the.place/you-host/updates");
  var newVersion = await mgr.CheckForUpdatesAsync();
  if (newVersion == null) return;
  await mgr.DownloadUpdatesAsync(newVersion);
  mgr.ApplyUpdatesAndRestart(newVersion);
  ```
  Source: <https://docs.velopack.io/getting-started/csharp>.
- There is an official Avalonia sample: <https://github.com/velopack/velopack/tree/1.2.161/samples/CSharpAvalonia> (references Avalonia 12.1.2, targets net8.0, not AOT).
- Sources (namespace `Velopack.Sources`): `SimpleWebSource` (any static HTTPS location), `SimpleFileSource`, `GithubSource(repoUrl, accessToken, prerelease)`, `GitlabSource`, `GiteaSource`, `VelopackFlowSource`, or a custom `IUpdateSource`. `GithubSource` without a token is subject to GitHub's 60 requests per hour per IP.
  Source: <https://docs.velopack.io/integrating/update-sources>.
  - Kite's current scheme (fixed URLs under `releases/download/{nightly,stable}/`) maps onto `SimpleWebSource` pointed at that folder, which avoids the GitHub API rate limit. That mapping is my reading, not a doc statement.
- Channels: every release belongs to one; default is the OS name (`win`, `linux`, `osx`). `UpdateManager` looks for `releases.{channel}.json` of the channel the installed build was packed with. Each OS/arch needs its own channel, so stable and nightly on two OSes means four channels, for example `win-stable`, `win-nightly`, `linux-stable`, `linux-nightly`.
  Source: <https://docs.velopack.io/packaging/channels>.
- Apply behaviour: `ApplyUpdatesAndRestart`, `ApplyUpdatesAndExit`, `WaitExitThenApplyUpdates` (kills the app after 60 s). A downloaded update is otherwise auto-applied on next launch unless `SetAutoApplyOnStartup(false)`.
- `UpdateManager` throws `NotInstalledException` when run from `bin/Debug` or `dotnet run`. Update code can only be tested from an installed build.
  Source: <https://docs.velopack.io/integrating/overview>.

### Verification of updates

- `UpdateManager.VerifyPackageChecksumAsync` checks file size, then SHA256 if the feed has it, else SHA1, and throws `ChecksumFailedException`.
  Source: <https://github.com/velopack/velopack/blob/1.2.161/src/lib-csharp/UpdateManager.cs> (lines 478 to 505).
- The hashes come from `releases.{channel}.json`, which is fetched from the same place as the package. I found **no** detached signature or public-key check for packages or the feed in the docs or in that file. This is weaker than Tauri's minisign model: whoever can write to the release location can ship an update.
- The signing docs cover OS code signing only: Authenticode via `--signParams` (signtool, Windows only), `--signTemplate` (any tool, for example JSign), Azure Artifact Signing (`--azureTrustedSignFile`, "works on every OS" since 1.3), and macOS codesign plus notarisation. Unsigned apps "may fail to run" and are more likely to trip SmartScreen.
  Source: <https://docs.velopack.io/packaging/signing>.
- Whether `Update.exe` verifies Authenticode on the new package before applying it: **unconfirmed**.

## 3. NativeAOT and native DLLs

- `Velopack.csproj` sets `<IsAotCompatible>true</IsAotCompatible>` for `net8.0`-compatible targets (it also targets net9.0 and net10.0).
  Source: <https://github.com/velopack/velopack/blob/1.2.161/src/lib-csharp/Velopack.csproj>.
- The docs have no page or sentence about NativeAOT (searched the whole docs tree). So: library is annotated AOT-compatible; a NativeAOT Avalonia app packed and updated end-to-end is **unconfirmed** and belongs in the packaging spike.
- Native DLLs: `--packDir` is "the folder containing your compiled application"; the installer extracts it to `current`, and "during updates, the entire `current` directory will be replaced". A Rust cdylib and FFmpeg DLLs beside the exe are just more files in that folder. There is no doc statement naming native DLLs specifically.
  Sources: <https://docs.velopack.io/packaging/overview>, <https://docs.velopack.io/packaging/operating-systems/windows>.
- Consequence: anything the app writes into its own folder is lost on update. Settings, logs and clips must live elsewhere (see <https://docs.velopack.io/integrating/preserved-files>).
- `.pdb` files are excluded by default (`--exclude` default is `.*\.pdb`).
- Locked files: if anything in `current` is in use the updater tries to kill processes running from it, then prompts the user. A stray helper process holding `libkite.dll` would block updates.
  Source: <https://docs.velopack.io/packaging/operating-systems/windows>.

## 4. Windows install details

- Location and layout:
  ```
  %LocalAppData%\{packId}
  ├── current\            (app files, sq.version)
  ├── Update.exe
  └── YourApp.exe         (execution stub; shortcuts point here)
  ```
- Scope: "The `Setup.exe` installer is per-user and installs to `%LocalAppData%\{packId}`, so it does not require elevation." Per-machine needs `--msi --instLocation PerMachine`, which installs to `Program Files\{publisher}\{packTitle}` and does need elevation. Docs master describes MSI; whether it is in 1.2.161 or only 1.3 is **unconfirmed**.
- Identifier: `--packId` is the install folder name and the app identity. `--packTitle` sets shortcut names and the Apps & Features name. Docs recommend `<CompanyName>.<AppName>`.
- Setup.exe flags (help text for 1.2.161):
  ```
  -s, --silent           Hides all dialogs and answers 'yes' to all prompts
  -v, --verbose          Print debug messages to console
  -l, --log <FILE>       Enable file logging and set location
  -t, --installto <DIR>  Installation directory to install the application
  [-- EXE_ARGS...]       Arguments passed to the started executable
  ```
  `--silent` also stops the app launching after install.
- The installer is one-click with no wizard; it creates Start Menu and Desktop shortcuts by default, then launches the app.
  Sources: <https://docs.velopack.io/packaging/installer>, <https://docs.velopack.io/packaging/operating-systems/windows>, <https://docs.velopack.io/reference/cli/> (Setup.exe section).
- Kite today installs via NSIS under the Tauri identifier. Velopack will install to a different folder with a different uninstall entry, so the old install is not replaced automatically. Removing the 1.x install is the bridge's job. That is my conclusion from the two layouts, not a doc statement.

## 5. Migration and cross-building

- Official migration guides exist for **Squirrel** and **ClickOnce** only: <https://docs.velopack.io/migrating/squirrel>, <https://docs.velopack.io/migrating/clickonce>. The docs tree has nothing on NSIS, Tauri, Electron or WiX. A Tauri-to-Velopack handoff has no official recipe.
- Cross-compiling packages: "It is possible to create Windows packages on any OS", same for Linux packages; macOS packages only on macOS. Use the directive form: `vpk [win] pack ...`, `vpk [linux] pack ...`.
- Signing caveat: `--signParams` needs `signtool.exe` (Windows only). From other hosts use `--signTemplate` or Azure Artifact Signing.
  Source: <https://docs.velopack.io/packaging/cross-compiling>.
- NativeAOT host requirement, Microsoft: "Native AOT does not support cross-OS compilation. Cross-OS compilation with Native AOT requires some form of emulation, like a virtual machine or Windows WSL." Cross-architecture (x64 to arm64) on the same OS is supported.
  Source: <https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/cross-compile>.
- Windows NativeAOT prerequisite: Visual Studio 2022 or later with the "Desktop development with C++" workload.
  Source: <https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/>.
- Linux NativeAOT note: "A Native AOT binary produced on Linux machine is only going to work on same or newer Linux version." Build on the oldest distro you intend to support. (Same page.)
- Net effect on Kite CI: today the Windows installer is cross-compiled on the self-hosted Linux runner with `cargo-xwin`. A NativeAOT Avalonia exe cannot be produced that way. Either the Windows job moves to a Windows runner, or the app ships as a self-contained (non-AOT) publish, which .NET can cross-publish. `libkite.dll` can still be cross-built with `cargo-xwin`.

## 6. What the Tauri 1.x updater does with a downloaded update

Kite pins `tauri-plugin-updater` **2.14.1** (`Cargo.lock`). Source: <https://github.com/tauri-apps/plugins-workspace/blob/updater-v2.14.1/plugins/updater/src/updater.rs> and `config.rs` beside it.

### Signature

- The downloaded bytes are verified with minisign against `plugins.updater.pubkey` from `tauri.conf.json` before install: `public_key.verify(data, &signature, true)`. The signature is the base64 string in `latest.json` for that platform.
- After the signature passes, the version in the signature's trusted comment is compared with the announced version. If the signature carries no version, this is only enforced when `require_signed_version` is set.
- So a bridge artifact must be signed with Kite's existing updater private key. Nothing else is trusted. This needs the real key, which the spike is not to touch; a throwaway key and a test build are the way to rehearse it.

### Windows

- Accepted payloads: a raw PE `.exe` (treated as NSIS), a raw `.msi`, or a `.zip` containing one of them. Detection is by magic bytes (`infer::app::is_exe`), not by file name.
- The bytes are written to `%TEMP%\{app_name}-{version}-updater-*\{app_name}-{version}-installer.exe`.
- Launched with `ShellExecuteW(NULL, "open", file, parameters, NULL, SW_SHOW)`, then the app calls `std::process::exit(0)` immediately.
- Parameters for an exe, in order:
  1. install mode flag: `/P` for `passive` (the default), `/S` for `quiet`, nothing for `basicUi`
  2. `/UPDATE`
  3. if restart-after-install is on (default true): `/R` (not in `basicUi`), then `/ARGS` followed by the app's current command-line arguments
  4. any extra `installerArgs` from config
- Kite's `tauri.conf.json` sets no `windows.installMode`, so the call is `<installer>.exe /P /UPDATE /R /ARGS [app args]`.
- What a bridge installer must therefore satisfy:
  - be a PE executable (or a zip holding one), signed with the Kite minisign key
  - not fail on unknown switches `/P /UPDATE /R /ARGS ...`
  - cope with the old app having just exited (it does not wait for the installer)
  - `"open"` verb means no forced elevation; a manifest that requests admin will raise UAC
- Velopack's `Setup.exe` advertises only `--silent`, `--verbose`, `--log`, `--installto` and `-- EXE_ARGS`. How it reacts to `/P /UPDATE /R /ARGS` is **unconfirmed**; a strict argument parser would exit with an error. Test this first. If it rejects them, the bridge is a small NSIS or Rust stub that ignores its arguments, uninstalls 1.x, and runs the embedded Velopack `Setup.exe`.

### Linux

- Expected structure per the source comment: `[AppName]_[version]_amd64.AppImage.tar.gz` containing the `.AppImage`. The code also accepts a **raw AppImage**: payload must be either gzip or an ELF file, otherwise `InvalidUpdaterFormat`.
- For a gzip payload it untars and takes the first entry whose extension is `AppImage`.
- Install: rename the running AppImage to a temp backup on the same filesystem, write the new file to the same path with the old permissions, restore the backup on failure. The target path is the current AppImage path.
- A `.sig` file is what the bundler emits; the updater only needs its contents in `latest.json`.
- Only AppImage installs update (deb and rpm have their own paths, selected by bundle type).
- So on Linux the bridge can be direct: publish the Velopack-built Kite 2.0 AppImage, minisign-signed with the Kite key, as the `linux-x86_64` entry. Tauri overwrites the old AppImage in place and the next launch is 2.0. Whether Velopack's AppImage then self-updates correctly from that path and file name is **unconfirmed**.

## Open items for the spikes

1. Run a Velopack `Setup.exe` with `/P /UPDATE /R /ARGS x` and record the exit code and behaviour.
2. Pack and update a NativeAOT Avalonia build with `libkite.dll` and FFmpeg DLLs in `--packDir`; confirm the update replaces them.
3. Decide whether missing package signatures are acceptable, or add a minisign check in a custom `IUpdateSource` before calling `DownloadUpdatesAsync`.
4. Rehearse the Tauri-to-Velopack jump with a throwaway minisign key and a test app id, on Windows and on an AppImage.
5. Check whether `--msi` exists in 1.2.161 before relying on it.
