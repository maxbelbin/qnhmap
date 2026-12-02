# Area QNH Overlay

A vatSys plugin for Australian en route controllers. It displays the Bureau of Meteorology’s forecast QNH beneath each area number on the QNH_AREA overlay and updates pressures and split-area boundaries every 30 minutes.

## Install on Windows

1. Close vatSys and download the `AreaQNH-v*.zip` file under **Assets** on the [latest release](https://github.com/maxbelbin/qnhmap/releases/latest).
2. Right-click the downloaded ZIP and open **Properties → General**. If **Unblock** appears, tick it and click **OK** before extracting. This covers both DLLs.
3. Choose **Extract All**. Set the destination to your active Australia profile's **Plugins** folder, usually `Documents\vatSys Files\Profiles\Australia\Plugins\`. The ZIP creates **AreaQNH**. When upgrading, allow Windows to replace the existing files.
4. Check that `AreaQNH.dll` and `0Harmony.dll` are together in `Plugins\AreaQNH\`. A copy of the installation instructions is in `AreaQNH\INSTALL.txt`.
5. Start vatSys with the Australia profile and enable **QNH_AREA** on the radar display. Open **Tools → Area QNH details** and check the version in the title matches the ZIP you installed. Select an area to read the pressures, UTC validity and Bureau wording. **Refresh now** checks immediately.

**Already extracted the ZIP and the plugin won't load?** Close vatSys. In `Plugins\AreaQNH\`, right-click `AreaQNH.dll` and `0Harmony.dll` in turn. Open **Properties → General** for each file, tick **Unblock** wherever it appears and click **OK**. Restart vatSys.

To uninstall, close vatSys and remove the plugin’s AreaQNH folder.

## Screenshots

**Australia-wide overlay.** The forecast QNH appears beneath each area number. In this view, Area 80 shows 1010 hPa.

![Australian radar scope with yellow QNH area outlines and pressure labels across the mainland and Tasmania](docs/screenshots/australia-qnh-overlay.png)

**Split forecast in Area 43.** The dashed yellow line separates the 1011 hPa and 1013 hPa portions of the same area.

![Close-up of Area 43 with 1011 beneath the area number and 1013 on the other side of the dashed line](docs/screenshots/area-43-split.png)

**Area QNH details.** Select an area to read the Bureau’s bulletin beneath the table. This v0.1.2 screenshot shows Area 20 selected and the forecast validity in UTC.

![Area QNH details window showing 31 current areas and the selected Area 20 bulletin](docs/screenshots/area-qnh-details.png)

## Reading the overlay

| On the scope | Meaning |
| --- | --- |
| A number below **Area NN** | Current forecast QNH at the area-number position, in hPa. |
| Dashed line with values on either side | A published geographic subdivision. The other values sit inside their respective portions. Zoom in if nearby labels are crowded. |
| **1011/1014** below the title | The area-number position is outside the outline or on the dividing line. The title shows both values, and each portion has its own label. |
| `SPLIT 1011/1014*` | The bulletin gives multiple values but a boundary could not be resolved. **Tools → Area QNH details** identifies the problem and shows the full wording. |
| **SEE TOOLS** | The wording needs interpretation, for example a time-qualified change. Read the full forecast in the details window. |
| **NEXT 1000Z** | The next bulletin starts at 10:00 UTC. No current issue for this area was available from the sources or the local cache. |
| **NO DATA** | There is no current or upcoming bulletin in hand for this area. |

The plugin checks on startup and every **30 minutes** with full coverage. It checks at expiry when a replacement is missing and retries after **5 minutes** while mapped areas lack current QNHs. On Windows it uses PowerShell’s **Invoke-WebRequest** and falls back to the system **curl.exe** if that request fails. Each attempt has a 16-second deadline. If the Bureau page is unavailable or shows only the next issue for a mapped area, the plugin checks the Air Oceanic archive for the still-active Bureau issue. If areas are still missing, it checks the Bureau’s national XML product (IDY40000) and the Australia profile’s chart.

Each successful download is saved as it arrives. For example, at 09:31 UTC an available 07:00–10:00 UTC issue stays on the scope, including its most recent effective amendment. At 10:00 UTC the plugin switches to the queued 10:00–13:00 UTC issue. On a fresh start this also works if the Air Oceanic server captured the active issue before the Bureau rolled forward. If the server missed that issue and the other feeds only have the next one, the scope shows its UTC start time.

The details window shows the PC’s UTC clock and the time of the last completed check. **Refresh now** checks the sources even while the profile map is loading. If the next bulletin arrives before its validity starts and there is no current bulletin for that area, the row reads **UPCOMING**. Select it to read the forecast and its start time. When it becomes valid, the pressure appears automatically. Moved split lines are replaced and merged areas lose their old lines. Cached pressures expire at the Bureau’s published time. The cache is under `%LOCALAPPDATA%\vatSys\AreaQNH`.

## QNH along route

Select an aircraft on the radar display and open **Tools → QNH along route**. The window follows the selected aircraft. Its first row shows the present position. The following rows show where the aircraft enters another area, crosses a split or reaches a forecast change on the way to a fix. Distances are cumulative nautical miles from the aircraft. Select a row to read the bulletin used at that crossing and its UTC validity.

The plugin follows the remaining vatSys flight-plan waypoints. It uses waypoint time estimates where available and falls back to groundspeed. A crossing can use an already-received future bulletin. **No valid forecast** marks a gap at the estimated time. **ETA unknown** means the route is known but vatSys supplied insufficient timing information. **See bulletin** marks wording the plugin could not resolve. The route stops at an unresolved waypoint.

## Watched areas

Open **Tools → Area QNH details** and tick **Watch** beside an area, or select its row and press **Space**. Watched areas move to the top. Tick **Watched only** to filter the table. Your choices are saved on this PC and restored when vatSys restarts.

When a watched forecast changes, **Recent change** shows the pressure change (for example, **1015 → 1012 hPa**), or identifies a changed split. Select the row to compare the previous wording with the current bulletin. The change stays visible for two minutes and appears below the scope pressure where there is room. A reissue with the same pressures and split stays quiet.

## How boundaries are drawn

The plugin reads the outlines and label positions from the loaded profile. It resolves named aerodromes and fixes through vatSys navigation data and reads explicit forecast coordinates, meridians and parallels. It understands compass-side, BETWEEN and REST clauses, including multi-fix paths and several subdivisions in one area.

The published text supplies the fixes. To draw a complete division, the plugin continues the first and last legs along their bearings on the map plane and clips the result to the displayed zone outline. The charted line is therefore a reconstruction from the written forecast. If a fix or region cannot be located confidently, the details window retains the source wording.

## Compatibility and verification

Built for .NET Framework 4.7.2 against vatSys **0.4.9305.35667**. For the drawing pass, the plugin uses Harmony 2.3.6, the same binary shipped with HoldPlugin 1.0.0 in the Australia profile. It draws into vatSys’s existing map pass, so a client update that changes the renderer can require a plugin update.

Version **0.1.7** fixes a startup fault that could leave both automatic checks and **Refresh now** stuck at the first check time. vatSys closes its splash screen before starting the radar window's message loop. The plugin now keeps checking until the vatSys process exits.

Version **0.1.4** was tested against the 1 December 2026 bulletin and the Australia profile. A replay from 00:57 to 01:00 UTC produced current pressures for all 31 areas and drew the splits in Areas 63 and 70. Two live manual checks with the map unloaded each returned 31 current areas. The regression checks also cover amendments, expiry, gaps in the Bureau feed, damaged cache entries and changes to split boundaries.

## Source and build

If you downloaded the source as a ZIP on Windows, open its **Properties → General**, tick **Unblock** if offered and click **OK** before extracting. If you already extracted the source, check the same setting on the bundled `AreaQNH\0Harmony.dll` before building.

With a .NET SDK and the .NET Framework 4.7.2 targeting pack installed, run these commands from the repository root. Set `VatSysBin` to the folder containing your `vatSys.exe`. Building the checks also builds the plugin.

```powershell
dotnet build .\Source\Tests\Checks.csproj -c Release '-p:VatSysBin=C:\Program Files (x86)\vatSys\bin'
.\Source\Tests\bin\Release\net472\AreaQNH.Checks.exe
```

On Windows, run the checks with `--windows-ui` to exercise automatic and manual checks after the splash screen closes, bulletin handover, watch controls and route selection. The test executable needs access to the vatSys runtime DLLs.

To install your own build, use `Source\bin\Release\net472\AreaQNH.dll` in the **AreaQNH** installation folder alongside `0Harmony.dll`. If you share the build, include `INSTALL.txt` and `Harmony-LICENSE.txt` from the repository’s `AreaQNH` folder in the ZIP with both DLLs.

## Feedback

Feedback is appreciated. Message Max on Discord at `@maxyifl`.

## References

- [Bureau of Meteorology Area QNH forecast](https://www.bom.gov.au/aviation/forecasts/area-qnh/)
- [Bureau of Meteorology national Area QNH XML](https://www.bom.gov.au/fwo/aviation/IDY40000.xml)
- [Bureau of Meteorology guide to Area QNH and subdivisions](https://www.bom.gov.au/aviation/data/education/area-qnh.pdf)
- [Area QNH chart used by the Australia profile](https://areaqnh.actuallyleviticus.xyz/static.html)
- [VATPAC Australia profile QNH map](https://github.com/vatSys/australia-dataset/blob/master/Maps/QNH_Area.xml)
- [vatSys plugin SDK](https://virtualairtrafficsystem.com/docs/sdk/)
- [Harmony](https://github.com/pardeike/Harmony). Its licence is included with the plugin.
