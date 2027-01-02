# COM3D2.ShortMenuLoader
A plugin dedicated to fixing Kiss's horrendous code and making edit mode loading as fast as it can be. Recommended you also get SMVD [https://github.com/InoryS/COM3D2.ShortMenuVanillaDatabase](https://github.com/InoryS/COM3D2.ShortMenuVanillaDatabase)

As the name suggests, this plugin will make your load into Edit mode a lot quicker. You will see large buffs to your loading speed if you have large mod folders. Players with little to no mods (inside of their Mod folder), OR players who already utilized CacheEditMenu and QuickEditStart may not notice any large differences.

In testing, this plugin has managed to cut the load times for some users by as much as 80-95% FROM VANILLA. Yes, it works.

I want to clarify that users who already have QuickEditStart and/or CacheEditMenu may not notice a huge improvement. But there should still be some improvement(usually a few seconds) and SML offers tweaks and a smart cache you won't get with those two plugins. All text here is written within the context of vanilla speeds.

Here I'll copy paste the diagram used for SMVD since it also pertains to SML. It may grant users a better understanding of how SML operates.

![image](https://user-images.githubusercontent.com/29824718/129419550-56d1cf43-3260-485b-a4e2-97a0dedd1a44.png)

## Highlights
- Self-correcting smart cache: Caches mods intelligently and uses it when it is available. Corrects itself when a mod is modified, deleted or added. This allows users with weaker computers to still attain fast speeds with no overhead.
- Multi-threading: Uses threads to do several load tasks in order to finish faster while causing your game no lag. Combined with Coroutines, it creates a faux async-await.
- Optimized code: Code was optimized to hell and back to ensure that it was as fast as could be without losing functionality.
- When-needed Icon Loads: QuickEditStart was integrated into ShortMenuLoader. Instead of loading every single icon during loading, icons are loaded when you open a category and only the icons for that category are loaded.
- BepinEx only.

## Cons
Changes this big bring some downsides. Luckily, this one has few.
- ~~Errors may hide: Some errors with menu files will not show anymore on your console. This is due to the multi-threading. However, they may still be available to see. You do need to locate and view your `output_log.txt` to do so though.~~ Corrected sorta. Logging now works properly.
- Compatibility: Changes this large have some compatibility issues with other plugins of a similar nature or that hook into modified functions. Luckily not many plugins do.

## Installation and builds for 1.10.4

The configuration option **Logging / Warn on Empty Mod Description** defaults to **false**, silencing warnings for empty setumei commands in loose-Mod menus. Set it to **true** to restore those diagnostics when menus are parsed. Changing it does not reparse cached menus. The setting is in BepInEx/config/ShortMenuLoader.cfg for COM3D2 2.x or BepInEx/config/org.krypto5863.com3d2.shortmenuloader.cfg for COM3D2.5 3.x.

Choose one DLL for your game and place it in `BepInEx/plugins`. Remove the previous `COM3D2.ShortMenuLoader.dll` when upgrading. Both editions use BepInEx 5.

| Game | Configuration | Release DLL under COM3D2.ShortMenuLoader.Plugin/bin/Release |
| --- | --- | --- |
| COM3D2 2.x, Unity 5.6 | `COM3D2-Release` | `COM3D2/net35/COM3D2.ShortMenuLoader.Plugin.dll` |
| COM3D2.5 3.x, Unity 2022.3 | `COM3D25_UNITY_2022-Release` | `COM3D25/net48/COM3D25.ShortMenuLoader.Plugin.dll` |

ShortMenuVanillaDatabase, Maid Loader and ShortStartLoader are optional. When available, the loader uses Maid Loader’s full-path snapshot and shares it with the initial ShortStartLoader 1.4.x legacy scan. The game supplies Newtonsoft.Json. COM3D2 2.x also needs the .NET 3.5 Task Parallel Library in `BepInEx/plugins/System.Threading.dll` (included in the COM3D2 release archive).

The first editor visit creates `BepInEx/cache/ShortMenuLoaderCache.names.v5.bin`. An existing `ShortMenuLoaderCache.names.v4.json` is imported once after validating the selected paths, sizes and UTC modification times. The binary cache stores category and color names so updated game builds can renumber them. A damaged cache is rebuilt from the menus. Subsequent visits reuse validated records while the Mod directory and filesystem snapshot remain current.

Open `COM3D2.ShortMenuLoader.Plugin.slnx` or run the following commands from the repository root with the .NET 10 SDK or later. A game installation is not required to build: the project references the matching Newtonsoft.Json (10.0.0.0 for COM3D2, 13.0.0.0 for COM3D2.5) and the .NET 3.5 Task Parallel Library from NuGet. Each edition also has a `-Debug` configuration. Plain `Release` builds both editions.

```powershell
dotnet build COM3D2.ShortMenuLoader.Plugin.slnx -c COM3D2-Release
dotnet build COM3D2.ShortMenuLoader.Plugin.slnx -c COM3D25_UNITY_2022-Release
```

GitHub Actions builds both editions on every push and pull request. Pushing a `v*` tag such as `v1.10.0` publishes release zips; the tag must match the `PluginVersion` constant in `ShortMenuLoader.cs`, which is the single source of the version.

The configuration option `Add 10,000 to Mod Item Priority` puts Mod items after the standard items. Duplicate menu names keep the first path encountered. The log includes the duplicate count and up to five examples.

Category buttons load uncached vanilla and loose-Mod icons over multiple frames, then refresh their Sprites with the loaded texture dimensions. Requested icons take priority over optional background preloading; disabling the preloader still keeps category icon reads and texture uploads out of the category-opening call. Reads, uploads and refreshes share a 3 ms budget per frame (one slow icon can exceed it). Missing icons retain the game's fallback and are not retried repeatedly.

Loose-Mod menus without an icon declaration are excluded before category, group and color registration. This also applies to existing caches without rebuilding them. Menus named `_porori` are not filtered by name: those with an icon declaration remain selectable. A declared icon whose texture is missing still uses the fallback described above.
