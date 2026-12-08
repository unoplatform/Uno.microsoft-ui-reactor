# Reactor Gallery on Uno's UWP host (`ReactorGalleryUno.Uwp`)

Runs [`ReactorGalleryUno`](../ReactorGalleryUno) on Uno's UWP CoreWindow host (`Uno.UI.Runtime.Uwp`), for Xbox in
Developer Mode and Windows desktop. Same recipe as the WinUI Gallery's `WinUIGallery.Uwp`:

- **A payload instead of a project reference.** `build-local.ps1` publishes the gallery's desktop target (portable,
  framework-dependent) to `obj\ReactorPayload\<Configuration>\`; the head packages that folder as content and
  `Program.cs` loads it through `AssemblyLoadContext.Resolving`.
- **The gallery runs as is.** `Program.cs` sets `ReactorApp.HostBuilderOverride` (swaps the desktop providers for
  `UseUwp`) and invokes the gallery's own entry point by reflection.
- **JIT, self-contained.** No NativeAOT.

## Which Uno runs

The UWP host only exists on the `dev/mazi/skia-uwp-host` branch of unoplatform/uno, so every Uno assembly is built
from a checkout of it (`-UnoHostSrcDir`, default `D:\Work\uno\uno-worktrees\skia-uwp-host-reactor\src`, which needs
`crosstargeting_override.props` from the host worktree). The payload's Uno copies, compiled against the Uno.WinUI
package in `global.json` (7.1.0-dev.61), are dropped: both are assembly version 255.255.255.255.

## Build

Needs Visual Studio's MSBuild (packaging) and Developer Mode.

```powershell
.\build-local.ps1 -Configuration Release   # loose layout, registered and launched on this PC
.\build-local.ps1 -Msix                    # Release, signed .msix under AppPackages
```

`-Msix` signs with the `CN=UnoUwpHostSampleTest` certificate in `CurrentUser\My`, or `-Thumbprint`.

## Xbox

```powershell
.\deploy-xbox.ps1 -XboxIp <console ip>
.\deploy-xbox.ps1 -XboxIp <console ip> -SkipInstall
```

Saves a screenshot and `LocalState\uno.log` under `shots\`. `-LaunchArgs` does nothing here: the gallery has no
launch-argument routing on Uno.
