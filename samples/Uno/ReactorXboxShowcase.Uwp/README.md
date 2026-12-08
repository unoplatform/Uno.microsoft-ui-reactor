# Reactor Showcase on Uno's UWP host (`ReactorXboxShowcase.Uwp`)

A small full-screen Reactor app ([`ReactorXboxShowcase`](../ReactorXboxShowcase)) packaged for Xbox in Developer Mode
and Windows desktop. Same recipe as [`ReactorGalleryUno.Uwp`](../ReactorGalleryUno.Uwp): `build-local.ps1` publishes the
desktop target as a payload, the head packages it, and `Program.cs` runs its entry point on Uno's UWP CoreWindow host.
Package: `UnoPlatform.ReactorShowcase.Uwp`.

## Autoplay

`demo=1` (launch argument, or `LocalState\launch-arguments.txt`, or on the command line of the desktop build) walks through
adding tasks, clicking, re-theming and pausing the live data on a timer, one 44 s loop, no input needed.
`deploy-xbox.ps1 -LaunchArgs demo=1` writes the file.

## Build

Needs Visual Studio's MSBuild (packaging) and Developer Mode. `-UnoHostSrcDir` is the `src` folder of an unoplatform/uno
checkout on the UWP host branch (default `D:\Work\uno\uno-worktrees\skia-uwp-host-demo\src`).

```powershell
.\build-local.ps1 -Configuration Release   # loose layout, registered and launched on this PC
.\build-local.ps1 -Msix                    # Release, signed .msix under AppPackages
```
