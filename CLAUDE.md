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
5. **Dokument `.spt`** = serialisierbarer Stack + Bake-Settings + Paint-Pixel (verlustfrei gepackt, `IO/ProjectFiles/PaintCodec`, Schema 2); Geometrie (`MeshData`) ist Runtime-Daten und wird nie im Dokument gespeichert.
6. **Keine Auto-Bakes.** Mesh Maps entstehen nur durch `StartBake` (Button, F2, MCP). Nach Mesh- oder Auflösungswechsel (und ohne gespeicherte Maps) sind sie neutral, die App zeigt nur den Rebake-Hinweis. Fertig gebakte Maps liegen gepackt (Bit-Tiefe in `config/behavior.toml`) im App-Cache (`IO/ProjectFiles/BakeCache`), die `.spt` merkt sich nur ihre IDs. Fehlt die Datei (anderer PC, Cache geleert), neu baken. Leeren: Settings > Storage.
7. **Shortcuts:** Befehle in `App/Services/Shortcuts.cs`, Standard-Tasten in `config/shortcuts.toml`; Ausführer implementieren `IShortcutHandler`, geändert wird in Settings > Shortcuts.
8. **Konfiguration** steht in `config/*.toml` (Farben, Größen, Verhalten, technische Grenzen), gelesen über `Core/Config/AppConfig`. Keine neuen festen Werte dieser Art im Code; Regeln in `docs/ui-standard.md`. Nutzer-Einstellungen gewinnen darüber.
- **Malen muss flüssig bleiben:** Mauspositionen werden gesammelt und pro Bild in einem Strahltest und einem Dab-Lauf gemalt (`FlushDabs`). Beim Malen wird nur der bemalte Bereich neu zusammengerechnet (`MaterialEngine.Regions.cs`). Jeder Compositing-Shader addiert `RegionOrigin` auf seine Texel-Position; Dispatches gehen über `Groups`, Root-Signature über `Bind`. Passes, die Nachbar-Texel lesen (Blur/Sharpen/Warp), rechnen die ganze Map und müssen in `NeedsNeighbours` stehen.
- **Startseite** (`Views/StartView`): liegt beim normalen Start über dem ganzen Fenster (nicht bei Datei-Argument, Recovery oder Testläufen; `SPAINTER_START=1` erzwingt sie), auch über File > Start Screen. Links „Recent“ (4) und „All Projects“ (`AppState.Projects`), rechts Infos zum gewählten Projekt oder die Einstellungen für ein neues. Bild und Infos liegen in `%LOCALAPPDATA%\SPainter\previews` (`Services/ProjectPreviews`, entsteht beim Speichern, fester Blickwinkel `preview-yaw/pitch`). Beim Öffnen/Anlegen liegt eine Ladekarte über dem Fenster bis zum ersten Bild.
- **Vorschaugröße** (`MaterialEngine.Preview.cs`): Sets über dem Limit (Settings > Textures, Standard 4096) rechnen kleiner, nur der Export rechnet in Set-Auflösung. Sets mit Paint-Layer oder Paint-Maske bleiben voll. Mesh Maps werden in der Vorschaugröße gebacken und beim Größenwechsel skaliert. Größe immer über `SizeOf(set)`, nie `set.Resolution`.

- **Material-Workflow pro Projekt** (`Project.Workflow`: Metallic | Specular; Wahl bei „New“, änderbar im Fenster „Project“ (Workflow, Texture Sets mit Auflösung, Mesh-Teile), MCP `project_set_workflow`): Specular-Projekte nutzen Albedo, Specular-Farbe und Smoothness (Anzeige; gespeichert bleibt Roughness). Eigene Specular-Map in `SetMaps`, gemalte Specular-Farbe liegt in Paint-Textur 6. Wechsel rechnet Layer-Werte um (`Core/Commands/WorkflowCommands`), gemalte Metallic/Specular-Pixel werden nicht umgerechnet. Export-Templates tragen ihren Workflow.
- **Verlinkte Masken** (`MaskEffect.LinkOf`, `Core/Document/MaskLinks`): Ein Link nimmt Typ, Regler, Breakup und gemalte Pixel vom Original; an/aus, Stärke, Blend sind pro Stelle. Immer über `MaskLinks.Source(m)` lesen. Wird das Original gelöscht, rückt es an die Stelle eines Links (`Commands/MaskPromotion`). Library und MCP speichern die Werte, nicht den Link. Layer-Links sind Instanzen. Links sind in der Liste hervorgehoben.
- **Layer-Liste:** Masken und Layer per Ziehen verschiebbar; Rechtsklick: Cut/Copy/Paste/Paste as Link/Duplicate/Create Link/Delete. Kopien entstehen über `DocumentJson.Clone` plus `MaterialEngine.CopyPaint`. Ein versteckter Layer zeigt seine Kinder als aus, ihre Einstellung bleibt.
- **Objekt-Layer** (`Core/Document/Objects.cs`, `shaders/objects.hlsl`): Formen, Decals, Text und Pfade sind Objekte, keine Pixel; gezeichnet wird beim Compositing aus der Texel-Position. "Apply to Paint Layer" schreibt sie in Paint-Texturen (mit 5. Textur für Decal-Normals). Decal-Sets: `Library/Decals/<Set>/`, Text-Bilder: `Library/TextStamps/`.
- **Ein Objekt pro Layer:** Jedes gesetzte Objekt (Form, Decal, Text) bekommt einen eigenen Layer mit seinem Namen (`ObjectActions.Add`); die Properties zeigen direkt das Objekt. Alte Layer mit mehreren Objekten: „Split into Layers“.
- **Objekt-Griffe** (3D-Ansicht, Objekt-Werkzeug): Mittelpunkt verschiebt frei, zwei Pfeile nur waagrecht/senkrecht auf der Fläche (ohne Rücksicht auf die Drehung), der Eck-Punkt ändert Größe und Drehung. Der Ring am Ende der Richtungslinie kippt die Projektion (`Placement.Normal`, max. 80°, Doppelklick = wieder gerade); eine gekippte Richtung bleibt beim Verschieben fest, eine gerade folgt der Fläche. Gestrichelt: der Projektor. Ein Auswahlrahmen liegt bei jedem Werkzeug auf der Fläche. Drehung 0 (`MaterialEngine.ObjectAxes`): an Wänden zeigt oben nach oben, auf Böden nach hinten, dazwischen dreht es stetig (nur um 25° Gefälle nach hinten gibt es eine Wirbelstelle).
- **Adjustment-Layer** (`shaders/adjust.hlsl`): Farbe, Rauheit, Blur, Sharpen auf allem darunter (Blur im UV-Raum).
- **Library ziehen** (`Views/ShelfView`): Materialien, Smart Materials, Texture Sets und Decals lassen sich aufs Modell ziehen. Material = neuer Layer im Set unter der Maus, Decal = neues Objekt an der Stelle (`ViewportControl.DropDecal`). Decals sind eine eigene Kategorie (eingebaut: Hardware, Markings).
- **Stencil und Klonen** (`ViewportControl.Source.cs`, `ScreenSource`): der Pinsel malt ein bildschirmfestes Bild (Datei oder aufgenommene Kanal-Ansicht).
- **Verwischen** (`paint.hlsl` Smear): zieht die Paint-Pixel entlang der Pinselbewegung, jeder Dab ein eigener Durchlauf. Paint-Layer haben 4 Texturen, angewendete Objekte 5 (Normal) oder 6 (Specular).
- **Pinsel-Presets** setzen nur die Pinselform (Größe, Härte, Flow, Spacing, Jitter, Alpha). Material, Druck, Smoothing und Sichtbarkeit bleiben. Vorschau: `Services/BrushPreview` (CPU).
- **Pinsel und Werkzeug pro Projekt** (`Services/ToolMemory`, `brushes.json` im App-Ordner, nicht in der `.spt`). Dort liegen auch Auswahl (Layer, Maske) und offener Properties-Tab je gespeichertem Projekt (`RememberScene`/`RestoreScene`, kein Undo). Änderungen werden nach kurzer Pause ein Undo-Schritt im CommandBus (ändert das Dokument nicht, `HistoryChanged`).
- **Strich-Start:** Kopier- und Deckungstexturen bleiben zwischen Strichen bereit (`PrepareStroke`), frei beim Navigieren-Werkzeug.
- **Paint-Speicher:** entfernte Paint-Layer werden komprimiert im RAM geparkt (`MaterialEngine.Parked.cs`), Undo lädt sie zurück.
- **Partikel-Pinsel** (`ViewportControl.Particles.cs`): Partikel leben über die Zeit (Timer 33 ms), CPU-Raycasts, laufen nach dem Loslassen weiter und beenden dann den Strich (ein Undo-Schritt; `ParticlesFinish` bricht ab). Laufen um Kanten, fallen von Überhängen; Amount = Partikel pro Sekunde. Gemalt ohne Sichtbarkeitstest (auch Rückseite).

9. **Masken:** Der unterste Masken-Eintrag ist der Generator (`Layer.Generator`, Maskenfeld), sein Blend-Modus zählt nicht. Typen stehen in `Core/Document/MaskTypes.cs`: eigene Parameter (max. 12, Root-Konstanten) plus gemeinsamer Block (Invert, Contrast, Breakup, Warp, ...; Parameter-Puffer). Positions-Generatoren liegen je Kategorie in `shaders/mask_*.hlsli` (Pipeline entsteht erst bei Bedarf) und haben `mapping` 3D oder UV (UV = flache Ebene aus der Texelposition), Mesh-Typen und Filter in `composite.hlsl`. Ausgewählt wird im `MaskPickerPanel` mit Vorschau (`Services/MaskPreviews`). Instanzen gehen auch für Gruppen und über Texture Sets. Der Breakup ist ein eigener Kind-Generator (`MaskEffect.Breakup`, eine Ebene) mit allen Reglern, auch eigene Bilder; Stärke = `breakupAmount` des Effekts. Edge Wear und Dirt schneiden seine Form aus der Maske, Sharpness bestimmt die Härte. Die Curvature-Bake liest die geglätteten Vertex-Normalen um jeden Texel, darum erzeugen Facetten runder Low-Poly-Teile keine Edge-Wear-Linien.

11. **Zahlen-Zeilen (`ParameterRow`)**: Der Slider schreibt nur Werte zurück, die der User setzt (Ziehen, Klick, Pfeiltasten). Sein Bereichs-Clamp beim Wiederverwenden einer Zeile darf nie ins Dokument gelangen.

10. **Fensterbereiche wie in Blender** (`Core/Layout/AreaLayout`, `Controls/AreaHost`): Bereiche teilen (Kopfknöpfe, Ecke nach innen ziehen oder Rechtsklick auf die Fensterleiste), in jede Richtung zusammenführen (Ecke auf den Nachbarn oder Rechtsklick; Nachbarn werden passend zugeschnitten), neue öffnen über das Menü „Window“; jede Änderung ist ein Undo-Schritt (`Services/LayoutCommand`), Inhalt pro Bereich wählen; gespeichert in state.json, „View > Reset Layout“. Fest bleiben Menüleiste (mit Undo/Redo, Bake, Export) und Statusleiste. Werkzeuge liegen senkrecht in der 3D-Ansicht (`Views/ToolBarView`), Werkzeug-Einstellungen daneben (`Views/BrushBarView`); die UV-Ansicht zeigt beides nur, wenn keine 3D-Ansicht offen ist. Die Einstellungen sind eine schwebende Box (`Controls/FloatingPanel`): an der Griffleiste verschieben, unten rechts breiter ziehen (Höhe folgt dem Inhalt), Doppelklick setzt zurück; Platz in `state.json`. 3D- und UV-Ansicht gibt es je nur einmal. Die Rahmen werden nur versteckt und verschoben, nie umgehängt (sonst würde die 3D-Ansicht neu aufgebaut). Neue Ansicht: in `MainWindow.AreaViews` eintragen, mit eigenem Lucide-Icon (alle unter `assets/lucide/icons`, nach `App/Assets/icons` kopieren, nie selbst zeichnen). Eine Ansicht hat keine eigene Titelzeile: `x:Name="TitleBar"` + `x:Name="Actions"` wandern in den Fensterkopf. Akzentfarbe ist Petrol wie das Logo. Zusammengehörige Schalter: `Border.segments` mit `ctl:SegmentPanel`. Menüleiste öffnet nur per Klick. Stil matt: kräftige Farbe nur an Primärbutton, aktivem Werkzeug und Auswahlstreifen.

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
- Eingeschaltete Schalter zeigen unten einen Strich (`AccentButton.IsOn`): Zustand nie nur über Farbe.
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

*Letztes Update: 2026-12-13 – Objekt-Layer (Formen, Decals, Text, Pfade), Adjustment-Layer, Partikel-Pinsel, Undo-Reichweite, Kantenglättung.*
