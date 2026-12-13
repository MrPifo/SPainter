# CLAUDE.md – SPainter

> **Wartung:** Diese Datei ist der einzige Einstiegspunkt für jeden Chat. Sie wird von mir bei jeder Session gepflegt: sobald sich Architektur, Projektstruktur, Build-/Testabläufe oder wichtige Entscheidungen ändern, wird sie im selben Commit mit aktualisiert ("Letztes Update"-Zeile unten mitführen).

## Was das Projekt ist

**SPainter** ist ein Node-basierter Textur-Painting- und Baking-Editor für 3D-Modelle (.NET 10 / C#):
Prozedurale PBR-Layerstacks (Fill, Paint, Instance, Group) mit Masken, GPU-raytraced Map-Bake (Normal, Height, AO, Bent Normal, Curvature, Thickness, ID), Handpainting auf der Mesh-Oberfläche und Export für Unity (inkl. Editor-Link-Package).
Autor: Sperlich · Version `0.1.0` · nur Windows (D3D12)

## Stack

| Was | Wie |
|---|---|
| Runtime | .NET 10, C# latest, Nullable + ImplicitUsings, **TreatWarningsAsErrors** |
| UI | Avalonia 12.2.1, FluentAvaloniaUI 3.1.0, CommunityToolkit.Mvvm 8.4.2 |
| GPU | Vortice.Direct3D11/12 + Dxc (D3D11 via ANGLE-Compositor für Avalonia, D3D12 für Engine/Bake), eigene HLSL-Quellen in `shaders/` |
| Persistenz | eigene `.spt`-Datei (Document + Mesh), Microsoft.Data.Sqlite nur als Abhängigkeit; Einstellungen als JSON |
| Distribution | Velopack (Installer, Auto-update, File-Hooks) |
| Logging | Serilog via Microsoft.Extensions.Logging |
| MCP | ModelContextProtocol.AspNetCore – die App kann extern gesteuert werden |

Zentrale Paketversionierung (`Directory.Packages.props`), zentrales SDK (`global.json`). Nur `SPainter.slnx` bauen, nicht Spikes einzeln.

## Architektur (Reihenfolge = Abhängigkeitsrichtung)

```
Core  ← IO / Gpu ← Engine / Rendering ← Application ← App (+ Mcp, Export)
```

- **Core**: Dokumentmodell (`Nodes`, `TextureSet` mit Layerstacks), Kommandos + CommandBus, Parameter-Schema. Die einzige Stelle, in der das Dokument verändert wird.
- **Gpu**: D3D12-Device, Descriptor-Heaps, Frame-Inflight-Ring, Bindless-Shader-Library, shared-texture bridges (D3D11/D3D12 interop).
- **Engine**: `MaterialEngine` = GPU-Pipeline pro TextureSet: Attribute-Bake (UV-Raster → Raytraces → Bilateral-Blur/Jump-Flood), Compositing des Layerstacks in 8/16-bit Maps, Paint-Store (Brush-Dabs, Tiles, Undo-Snapshots), HighPoly-Cage.
- **Rendering**: Viewport-Renderer, Gpu-Ressourcen, Environment-Light (prozedurale Sky + Radiance-HDR).
- **Application**: `EditorSession` (Dokument-Mesh-Bindung, Save/Recovery, Mesh-Watch + Auto-reload), Library (Smart Materials, Texture Sets, Brush Presets, HDRIs, Environment-Katalog).
- **App** (Entry Point): Avalonia, UI-Themes/Controls, ViewModels, Dialogs, Services (`AppServices`, `AppState`, `JsonStore`, `CrashHandler`, `McpService`, `Shortcuts`, `Thumbnails`, `Updates`). Startet über Velopack in `Program.cs`.
- **Export**: Export-Templates (JSON, Single Source of Truth für Export und Unity-Link), Encoders (TGA/PNG), UnityLive-Link.

### Zentrale Muster

1. **CommandBus ist der einzige Mutator des Dokuments.** UI, MCP, Shortcuts und Skripte gehen alle durch ihn. Commands bündeln Changes in Undo-Schritten; `BeginInteraction`/`EndInteraction` macht Drag-Aktionen zu einem Step.
2. **UI und MCP lesen nie per Polling.** Sie reagieren auf typed `Changes` vom Bus (DocumentChanged, PaintedPixelsChanged).
3. **Node-IDs sind stabil, Versionen monoton wachsend.** Caches keyen auf Version, nicht auf Objektidentität.
4. **Engine ↔ App entkoppelt:** Bildcodecs, Paint-Liefern, Undo-Snapshot-Funktionen werden von oben ins Engine injiziert (Interfaces).
5. **Dokument `.spt`** = serialisierbarer Stack + Bake-Settings; Geometrie (`MeshData`) ist Runtime-Daten und wird nie im Dokument gespeichert.
6. **Keine Auto-Bakes.** Mesh Maps entstehen nur durch `StartBake` (Button, F2, MCP). Nach Mesh- oder Auflösungswechsel (und ohne gespeicherte Maps) sind sie neutral, die App zeigt nur den Rebake-Hinweis. Fertig gebakte Maps liegen gepackt (Bit-Tiefe in `config/behavior.toml`) im App-Cache (`IO/ProjectFiles/BakeCache`), die `.spt` merkt sich nur ihre IDs. Fehlt die Datei (anderer PC, Cache geleert), neu baken. Leeren: Settings > Storage.
7. **Shortcuts:** Befehle in `App/Services/Shortcuts.cs`, Standard-Tasten in `config/shortcuts.toml`; Ausführer implementieren `IShortcutHandler`, geändert wird in Settings > Shortcuts.
8. **Konfiguration** steht in `config/*.toml` (Farben, Größen, Verhalten, technische Grenzen), gelesen über `Core/Config/AppConfig`. Keine neuen festen Werte dieser Art im Code; Regeln in `docs/ui-standard.md`. Nutzer-Einstellungen gewinnen darüber.
- **Vorschaugröße** (`MaterialEngine.Preview.cs`): Sets über dem Limit (Settings > Textures, Standard 4096) rechnen kleiner, nur der Export rechnet in Set-Auflösung. Sets mit Paint-Layer oder Paint-Maske bleiben voll. Mesh Maps werden in der Vorschaugröße gebacken und beim Größenwechsel skaliert. Größe immer über `SizeOf(set)`, nie `set.Resolution`.

9. **Masken:** Der unterste Masken-Eintrag ist der Generator (`Layer.Generator`, Maskenfeld), sein Blend-Modus zählt nicht. Typen stehen in `Core/Document/MaskTypes.cs`: eigene Parameter (max. 12, Root-Konstanten) plus gemeinsamer Block (Invert, Contrast, Breakup, Warp, ...; Parameter-Puffer). Positions-Generatoren liegen je Kategorie in `shaders/mask_*.hlsli` (Pipeline entsteht erst bei Bedarf) und haben `mapping` 3D oder UV (UV = flache Ebene aus der Texelposition), Mesh-Typen und Filter in `composite.hlsl`. Ausgewählt wird im `MaskPickerPanel` mit Vorschau (`Services/MaskPreviews`). Instanzen gehen auch für Gruppen und über Texture Sets. Der Breakup ist ein eigener Kind-Generator (`MaskEffect.Breakup`, eine Ebene) mit allen Reglern, auch eigene Bilder; Stärke = `breakupAmount` des Effekts. Edge Wear und Dirt schneiden seine Form aus der Maske, Sharpness bestimmt die Härte. Die Curvature-Bake liest die geglätteten Vertex-Normalen um jeden Texel, darum erzeugen Facetten runder Low-Poly-Teile keine Edge-Wear-Linien.

11. **Zahlen-Zeilen (`ParameterRow`)**: Der Slider schreibt nur Werte zurück, die der User setzt (Ziehen, Klick, Pfeiltasten). Sein Bereichs-Clamp beim Wiederverwenden einer Zeile darf nie ins Dokument gelangen.

10. **Fester Fensteraufbau** (kein Docking): links Texture-Set, Layers und Library; Mitte Werkzeugleiste über 3D- und UV-Ansicht; rechts „Layer | Brush“; unten Statusleiste (History, Log). Nur Spaltenbreiten sind ziehbar (state.json). Stil matt: kräftige Farbe nur an Primärbutton, aktivem Werkzeug und Auswahlstreifen.

## Ordnerüberblick

| Pfad | Inhalt |
|---|---|
| `src/SPainter.*` | Die 9 eigentlichen Projekte (siehe slnx) |
| `tests/` | Core-, IO- und Architektur-Tests (Architektur prüft UI-Regeln bei jedem Build) |
| `shaders/` | HLSL-Quellen; kompiliert zur Laufzeit über Vortice.Dxc |
| `config/` | TOML-Konfiguration des Entwicklers (ins Core eingebettet, im Dev-Build direkt gelesen) |
| `unity/com.sperlich.spainter-link` | Unity 6 / URP 17 Editor-Package. Setzt Importe pro Map und baut ein Material pro TextureSet aus der Export-Manifest-Datei |
| `build/pack.ps1` | Velopack-Paketierung (CI läuft das nur bei `v*`-Tags) |
| `assets/hdri/` | Mitgelieferte HDRIs (nur CC0, Quellen in `SOURCES.md`; im Dev-Build live gelesen) |
| `docs/ui-standard.md` | **verbindlich** für UI |
| `SpikeS1..S7`, `SpikeS5Client` | Experimente von außen, liegen NICHT in der Solution. Nicht anfassen, nicht bauen, nicht referenzieren. |

## Build & Test

```powershell
dotnet build SPainter.slnx -c Release
dotnet test --solution SPainter.slnx -c Release --no-build   # Core + IO + Architektur (braucht keine GPU)
powershell ./build/pack.ps1 -Version 0.1.0                   # nur bei Release/Tag
```

CI: `.github/workflows/ci.yml` – Windows-Latest, Build + Test jeder Push/PR, Paketierung nur bei `v*`-Tags.
Wichtig: **Warnungen sind Fehler.** Neue Warnungen brechen den Build.
GPU-Projekte (Engine/Gpu) bauen ohne GPU-Karte, laufen nicht voll – Architektur-Tests umgehen das bewusst; neue Tests dort so angelegt.

## Laufzeitverzeichnisse

- `%LOCALAPPDATA%\SPainter` – `settings.json`, `state.json`, `shortcuts.json`, `viewport.json`, `crashes/`, `thumbs/`, `cache/bakes/`
- `%USERPROFILE%\Documents\SPainter\Library` – User-Library (Texture Sets, Smart Materials, Brushes, Alphas, HDRIs; Ordner wird bei Bedarf angelegt)

## UI-Standard (Kurzfassung, volle Regeln: docs/ui-standard.md)

- Views enthalten nur Bausteine (`Controls/`) und Tokens. **Keine** Farbcodes, Styles, CornerRadius, FontFamily in `Views/`. Verboten: rohe Buttons/ComboBox/ToggleSwitch etc.
- Farben nur in `config/theme.toml`, Größen in `config/style.toml`; Aussehen nur in `Theme/Styles.axaml` + `Controls.axaml`.
- Bausteine: `ctl:AccentButton`, `ctl:ParameterRow`, `ctl:ColorField`, `ctl:InfoTip`, …
- UI auf Englisch, `TextBlock.muted` statt Erklärabsätze; Hinweise als kleines `(i)`/Warning-Icon.
- Der Test `UiRules` prüft das bei jedem Build – Verstoß = CI-Fehler.

## Regeln für den Assistenten (immer einhalten)

1. **Niemals komplette Codebasen oder unbeauftragte Beispiele liefern.** Nur genau das, was verlangt wurde; Antworten kurz und kompakt.
2. Code-Kommentare minimal – nur dort, wo sie das Wichtigste erklären.
3. Keine Leerzeile zwischen Functions/Methods — alles kompakt gestapelt; Similar Functions werden als Regions bzw. direkt nebeneinander im Dokument zusammengehalten.
4. Sauberer, kompakter Code; Performance nur auf explizite Anfrage (dann eigene Optimization besprechen).
5. Dieser Chat: C#/.NET-Avalonia-Projekt. Nichts davon mit dem Arbeits-JavaScript (Rhino JavaScript 1.14.7) verwechseln.

## Globale Regeln

Die user-weite `C:\Users\Lion\.claude\CLAUDE.md` gilt immer zusätzlich. Relevant hier: STE/ELI5-Satzstil; Zusammenfassungen als `tldr Coles Notes`; nachfragen statt raten; wichtige Architektur-Entscheidungen vorher melden; sperlich-notes (MCP) passiv pflegen; Themen-Dateien unter `.claude/topics/` vor dem ersten Arbeiten am Thema lesen (`csharp.md` gilt für dieses Projekt).

## Bekannte Punkte

- Kein AGENTS.md, keine weitere CLAUDE.md im Repo (diese ist die Main).
- `.editorconfig` setzt Formatierung; TreatWarningsAsErrors erzwingt auch Analyzer-Disziplin.

---

*Letztes Update: 2026-12-13 – Curvature aus glatten Normalen, Drips als Laufspuren, Slider-Clamp-Fix, MCP `viewport_set_lighting`.*
