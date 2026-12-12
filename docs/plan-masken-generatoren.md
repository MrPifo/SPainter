# Plan: Masken-Generatoren neu und KI schlanker

Stand 2026-12-13: umgesetzt. Die Datei bleibt als Beschreibung der Entscheidungen.

Abweichungen: Vorschauen werden nur im Speicher gehalten (kein Platten-Cache). Das Maskenfeld und "Add effect" sind `ctl:MaskField`.

## Regeln
- Zuerst `CLAUDE.md` und `docs/ui-standard.md` lesen. Sie sind verbindlich.
- Jede Änderung am Dokument geht über den `CommandBus`.
- Warnungen sind Fehler. Keine Leerzeile zwischen Methoden, kaum Kommentare.
- In `Views/` keine rohen Controls, Farben oder Styles. Farben und Größen stehen in `config/*.toml`.
- Vorhandenes wiederverwenden. Keine neuen Pakete.
- Phasen in Reihenfolge. Nach jeder Phase muss beides grün sein:

```powershell
dotnet build SPainter.slnx -c Release
dotnet test --solution SPainter.slnx -c Release --no-build
```

- Pro Phase ein Commit (Englisch, kurze Stichpunkte). Nicht pushen. `SpikeS*` nicht anfassen.

## Ziel
- Jeder Layer hat ein Maskenfeld: Generator direkt wählen, weitere Effekte nur bei Bedarf.
- Generatoren nach Kategorie wählen, in einem Popup mit Kacheln, Suche und Vorschau.
- Alles prozedural im Shader und nahtlos. Die KI braucht weniger Layer und Effekte.

## Ist-Stand
- `src/SPainter.Core/Document/MaskTypes.cs`: Registry, `OpCode` je Typ, `MaxParams = 12`.
- `src/SPainter.Core/Document/Nodes.cs`: `Layer`, `MaskEffect`, `MaskBlend`, `InstanceLayer`.
- `shaders/composite.hlsl`: Masken-Shader mit Switch auf `OpCode`. `shaders/noise.hlsli`: nur Perlin und Fbm (auch von `bake.hlsl` und `bake_high.hlsl` eingebunden).
- `src/SPainter.Engine/MaterialEngine.cs`: baut Masken und Layer. Alle 32 Root-Konstanten sind belegt, nur 2 davon sind Füllwerte.
- UI: `Views/LayersView.axaml.cs` (Untermenü "Mask"), `ViewModels/ToolViewModels.cs` (`AddMask`, rechtes Panel), `ViewModels/ParameterViewModels.cs` (`AddMaskViewModel`), `Views/PropertiesView.axaml`.
- MCP: `src/SPainter.Mcp/Tools.cs`. Demo: `src/SPainter.Application/Demo/DemoStack.cs`. Fertige Materialien: `src/SPainter.Application/Library/BuiltInSmartMaterials.cs`.
- `layer_instance` kann nur Fill und Paint, keine Gruppen.
- Ein unbekannter Maskentyp oder Auswahlwert lässt heute das Öffnen der `.spt` scheitern.

## Entscheidungen
- **Maskenmodell:** Die Masken-Liste bleibt. Der erste sichtbare Eintrag ist der Generator, sein Blend wird ignoriert (rechnet wie Replace). Kein neues Feld im Dokument.
- **Parameter:** Parameter-Puffer (wie `FillExtra`) statt mehr Root-Konstanten. 12 Plätze für den Typ plus ein fester gemeinsamer Block.
- **Shader:** eine Pipeline je Kategorie über Defines (`ShaderLibrary` kann das), erst bei Bedarf gebaut.
- **Breakup:** erst in eine Hilfstextur rechnen, dann lesen.
- **Nahtlos:** Noise und Grunge in 3D, Muster und Kratzer als 2D-Triplanar.
- **Ein Stack für viele Sets:** Instanzen auch für Gruppen. Die Instanz hat eigene Maske und Deckkraft.
- **Mesh-Generatoren** (Edge Wear, Dirt, AO, Curvature, Thickness, ID, Gradient, Direction, Anchor) bleiben, als Gruppe "Mesh". Bei ihnen und bei Paint gibt es nur Invert, Contrast/Balance und Breakup.
- **Rotation:** ein Winkel, bei Volumen-Noise zusätzlich eine Achse (X, Y, Z).
- **AO:** Invert ist bei neuen AO-Masken an.
- **Fill** erscheint nicht mehr in der Auswahl (Typ bleibt ladbar). **Paint** steht oben im Popup.
- **Alte Projekte:** dürfen anders aussehen, dürfen aber nicht beim Öffnen scheitern.

## Phase 1: Sicheres Laden und Maskenfeld
1. `IO/ProjectFiles/ProjectFile.cs`: unbekannte Maskentypen und ungültige Werte überspringen und loggen.
2. `MaskTypes.cs`: `Category` ergänzen. `DefaultBlend` für Zusatz-Effekte: Generator Multiply, Filter Replace, Paint Max.
3. `MaterialEngine.cs`: der erste sichtbare Eintrag rechnet immer mit Replace.
4. Rechtes Panel: Abschnitt "Mask" mit Generator-Feld (hier noch Dropdown, ohne Blend), darunter "Add effect". Generator wechseln ist ein Undo-Schritt.
5. Layer-Panel: die Generator-Zeile zeigt keinen Blend-Text.

**Fertig, wenn:** ein Klick eine fertige Maske gibt und ein `.spt` mit unbekanntem Maskentyp öffnet (mit Test).

## Phase 2: Parameter-Fundament
1. Parameter-Puffer in `MaterialEngine.cs` und `composite.hlsl`. Er darf im Ring nie überschreiben, also vorher zählen oder wachsen.
2. Gemeinsamer Block in `MaskTypes.cs`: Invert, Contrast, Balance, Breakup (Quelle, Stärke, Größe, Seed), Warp, Rotation, Stretch.
3. Alte Einzelwerte entfernen (`contrast`, `balance`, `invert`, `noiseAmount`, `noiseScale`), sonst gibt es doppelte IDs.
4. Breakup zuerst nur mit den vorhandenen Noises.
5. Im Panel liegt der Block in einer zugeklappten `ctl:Section`.
6. `DemoStack.cs`, `BuiltInSmartMaterials.cs` und Tests anpassen.
7. `Application/Library/StackSpec.cs`: alte Smart Materials ignorieren unbekannte Parameter. MCP bleibt streng.

**Fertig, wenn:** Tests für Pack-Layout und eindeutige OpCodes grün sind und jeder Typ einen Shader-Zweig hat.

## Phase 3: Neue Generatoren
Shader je Kategorie (`noise.hlsli`, `grunge.hlsli`, `scratches.hlsli`, `patterns.hlsli`).
- Noise: Perlin, Simplex, Value, Ridged, Turbulence, Domain Warp, Voronoi (F1, Kanten, Zellwert), Grain.
- Grunge: Wolken, Flecken, Schmierer, Staubpunkte, Tropfen/Läufer (nach unten), Risse.
- Scratches: fein, grob, Scuffs, Brushed.
- Muster: Kacheln, Ziegel, Waben, Punkte, Streifen, Schachbrett, Gitter, Gewebe.

`sp.mask.noise` und `sp.mask.cells` behalten ihre ID. Neue Typen erscheinen automatisch als Breakup-Quelle und im MCP.

**Fertig, wenn:** kein Typ auf Würfel und Kugel sichtbare Nähte hat.

## Phase 4: Popup und Vorschau
1. Neuer Baustein in `App/Controls/`: links Kategorien, oben Suche, Kachel-Gitter. Style in `Theme/`, Eintrag in `docs/ui-standard.md`.
2. Vorschau: derselbe Masken-Shader auf einer flachen Ebene (128 px, Graustufen), zurücklesen mit `Readback`.
3. Cache wie in `App/Services/Thumbnails.cs`, Schlüssel mit Shader-Stand. Kacheln laden nacheinander.
4. Das Maskenfeld zeigt die Vorschau mit den aktuellen Werten.
5. Das Popup ersetzt das Dropdown und das Untermenü "Mask". Mesh-Typen bekommen ein Icon statt Vorschau.

**Fertig, wenn:** Suche geht, das erste Öffnen nicht ruckelt und `UiRules` grün ist.

## Phase 5: KI schlanker
1. Prüfen und beheben: `FindLayer` in `MaterialEngine.cs` sucht wohl nur in geladenen Sets, eine Instanz auf ein anderes Set bliebe leer. Die Signatur muss den ganzen Quell-Baum enthalten.
2. Gruppen-Instanzen (`MaterialEngine.cs`, `Tools.cs`, `ToolViewModels.cs`) mit Schutz vor Zyklen. Warnung, wenn die Quelle handgemalte Masken hat.
3. `Application/StackCleanup.cs` und MCP-Tool `stack_cleanup` (`dryRun=true` als Standard, ein Undo-Schritt). Weg: unsichtbar, Deckkraft 0, kein Kanal aktiv, leere Gruppe, Instanz ohne Quelle, ausgeblendete Effekte. Bleiben: Anchor-Layer und Quellen von Instanzen.
4. MCP-Regeln in `app_capabilities` und Tool-Beschreibungen: wenige Layer, keine toten Layer, eingebautes Invert nutzen, Details einmal bauen und instanzieren, am Ende `stack_cleanup`.
5. `stack_build` mit `replace=true` warnt, wenn Instanzen auf gelöschte Layer zeigen.

**Fertig, wenn:** Aufräumen und Gruppen-Instanzen Tests haben.

## Risiken
- DXC kompiliert beim Start auf dem UI-Thread ohne Cache. Startzeit im Blick behalten.
- Teure Generatoren bei 4K und vielen Layern können einen GPU-Timeout auslösen.
- `StructuredBuffer` packt anders als Root-Konstanten: C#-Struktur und HLSL müssen genau passen.
- Triplanar kann Kratzer und Kacheln in Übergängen doppeln.
