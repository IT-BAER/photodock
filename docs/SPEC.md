# Photodock spec v1.0 (grilled 10 December 2026)

Free, MIT-licensed Windows 11 photo app: view, edit, and import from phones. Reference: Windows-Fotoanzeige 2026.11090.22001.0 (the last Photos build with Import). No OneDrive, no iCloud, no AI, no telemetry.

## Decisions (user)
| Branch | Decision |
|---|---|
| Name / repo | Photodock, GitHub IT-BAER/photodock, private until release, MIT |
| Stack | WinUI 3 (Windows App SDK) + .NET 10, MSIX |
| Min OS | Windows 11 only (10.0.22000+) |
| Distribution | Microsoft Store (MSIX) only |
| Language | English, German, Spanish, French, Japanese, Korean, Polish, Portuguese (Brazil), Russian, Chinese (Simplified); follows Windows display language |
| Theme | Follow Windows light/dark, Mica, Windows accent |
| Telemetry | None; local crash log only |
| Release | Everything in one v1.0 release (no public interim versions) |
| Release test device | Galaxy A56 (SM-A566B) only |

### Library and viewer
- Indexed catalog in local SQLite: Pictures + import destination indexed on first start; more via "Ordner hinzufügen"; file watcher keeps it current.
- Left nav like the reference: Katalog, Favoriten, Alben, indexed folders, Dieser PC, connected phones. No OneDrive/iCloud entries.
- Date-grouped grid with timeline scrollbar; full view with zoom, filmstrip.
- Favorites (heart), EXIF info panel (date, camera, size, GPS as text), slideshow.
- Delete to recycle bin, rename, copy, Windows share, open in Explorer, set as wallpaper.
- Albums stored in the DB (files stay in place).
- Search: file name, folder, date ("Dezember 2026", "2026-12"), camera model (EXIF).
- Formats: JPEG, PNG, GIF, WebP, HEIC/HEIF, MP4/MOV playback with thumbnails.

### Import
- Tray agent (separate process, MSIX startup task, on by default; toggle in Photodock settings and Windows Startup settings) watches for phones in MTP/PTP mode.
- Toast "Galaxy A56: N neue Fotos" -> click opens Photodock on the import gallery with "Neue auswählen (N)" preselected.
- Import gallery like the reference: Total N, "Alle auswählen (N)", "Neue auswählen (N)", "Keine neuen Fotos".
- Import dialog: "N Elemente importieren", destination folder (confirm/change), checkbox "Elemente nach dem Import von <Gerät> löschen" (off by default; deletes only copied and verified items, with a permanent-delete warning).
- Destination default like the reference: Pictures\YYYY-MM-DD NNN per import; user can change root and structure (none / year / year-month / year-month-day).
- HEIC photos become JPEG files (setting, on by default): own decoder in Photodock.Core, quality 95, Exif data, XMP metadata and colour profile are kept, the HEIC on the PC is deleted after the JPEG was read back. HDR brightness, the depth data of a portrait photo and the video of a motion photo are lost. A photo that a JPEG cannot hold correctly (HDR only, transparent, several pictures, also the photo without blur in a Samsung portrait, unknown colours), that no test covers, or that the phone also saved as JPEG stays HEIC, and the result message counts it.
- "Already imported" record: per device ID, key = file name + size + date taken (own SQLite table; Windows' SelectNew mode fails on this PC with E_INVALIDARG).

### Editor (save as copy by default; split button offers overwrite)
- Crop (free, 1:1, 4:3, 16:9, original), rotate, flip, straighten.
- Brightness, exposure, contrast, highlights, shadows, saturation, warmth, tint, vignette.
- Filter presets, red-eye removal, spot-fix brush.
- Markup (pen, highlighter), resize presets, export JPEG/PNG/WebP with quality.

## Technical assumptions (mine, not grilled)
- Solution: Photodock.Core (net10.0: catalog DB, import planner, dedup record, path naming, search parser) + xUnit tests; Photodock.Device (Windows.Media.Import wrapper); Photodock.App (WinUI 3, single-project MSIX); Photodock.Agent (headless tray/watcher, DeviceWatcher on WPD, AppNotification toasts).
- Never read PhotoImportSession.DestinationFolder before setting it: the getter creates an empty dated folder in Pictures (measured 10 December 2026).
- Editor rendering with SkiaSharp (MIT) on the CPU: preview and saved file use the same code, CI can test it, and it writes WebP, for which Windows has no encoder. Markup strokes are drawn with Skia (WinUI 3 has no InkCanvas).
- Thumbnails via Windows shell thumbnails (Windows keeps the cache); HEIC via WIC + HEIF Image Extensions.
- CI: GitHub Actions windows-latest, build + Core tests on push to main.
- Windows App SDK and package versions verified on NuGet at scaffold time.

## Risks
- Store name "Photodock" may be taken; check in Partner Center before the listing.
- One-release scope is large (import + catalog + viewer + editor + agent + Store); internal milestones keep it testable but nothing reaches users until v1.0.
- Only Galaxy A56 is release-tested; iPhone (Apple driver, HEIC, Live Photos) stays untested.
- Windows.Media.Import is an old WinRT API and hangs on some file pairs (RAW saved before the JPEG of the same name). `FolderScan` reads the phone over Windows.Devices.Portable.StorageDevice then, and is the fallback if Microsoft removes the API.

## Internal build order (not releases)
1. Repo, solution, CI, Core tests.
2. Import: device detection, gallery, dedup record, import dialog, delete-after-import.
3. Tray agent + toast + startup task (the startup task needs MSIX and lands in step 7; until then the app starts the agent). In the package the app starts it too, unless the user closed it since the last sign-in.
4. Catalog indexer + grid + full view + search.
5. Viewer extras: favorites, albums, info panel, slideshow, file actions, video.
6. Editor.
7. Localization pass, MSIX packaging, release gate, Store submission.
