# UI-Standard

SPainter folgt dem UI-Standard von AditoHub. Ziel: wenige, wiederverwendbare Bausteine. Keine Einzellösungen pro View.
Der Test `UiRules` (Architektur-Tests) prüft die Regeln bei jedem Build in der CI.

## Grundregeln

1. Views setzen nur Bausteine und Tokens zusammen. Sie definieren kein eigenes Aussehen.
2. Farben stehen nur in `config/theme.toml`. Überall sonst `{DynamicResource NameBrush}` oder `NameColor`.
3. Aussehen (Styles, Templates) steht nur in `Theme/Styles.axaml` und `Theme/Controls.axaml`.
4. Fehlt ein Baustein, wird er in `Controls/` gebaut und hier eingetragen. Nicht in der View nachbauen.
5. Eine Farbe hat immer dieselbe Bedeutung. Gleiche Funktion sieht überall gleich aus.
6. Oberfläche auf Englisch. Labels kurz und konkret.
7. Die App wirkt seriös: kein Fließtext in Panels und Dialogen. Eine Erklärung oder ein Hinweis steht nur da, wo er echten Mehrwert bringt, und dann als kleines (i)-Icon (`ctl:InfoTip`) mit Tooltip beim Hover. Nie als Absatz unter der Überschrift. Hinweise, die der Nutzer bemerken soll (zum Beispiel "Rebake nötig"), sind ein `InfoTip Kind="Warning"`, still und klein.
8. Tooltips sind kurz, in ganzen Sätzen und gut lesbar (max. 300 breit). Optional ein fetter Titel. Das Aussehen steht global in `Styles.axaml` (`ToolTip`).

## UX-Regeln (seriöse App)

Grundsatz: Bekannte Desktop-Muster nehmen, nichts erfinden. Vor neuem Popup, Dialog oder Ablauf in den Richtlinien nachsehen und eine neue Regel hier eintragen.

- Nur zeigen, was der Nutzer gerade braucht. Keine doppelten Angaben, keine Überschrift, die nichts sagt.
- Kein Button, wenn ein gewohnter Shortcut reicht (Esc = Abbrechen).

### Fortschritt
- Bestimmter Balken, sobald die Dauer schätzbar ist. Unbestimmt nur als Notlösung. (Apple HIG, Fluent)
- Ein Balken über alle Schritte. Er springt nie zurück. (Fluent)
- Kein zweiter Balken für Teilschritte. (Windows-Richtlinie)
- Text: was gerade passiert, Zähler, Prozent. Eine Zeile.
- Lange Prozesse sind abbrechbar. (Fluent, Apple HIG)
- Popup klein halten und so legen, dass es das Ergebnis nicht verdeckt.

Quellen: [Fluent 2 Progress bar](https://fluent2.microsoft.design/components/web/react/core/progressbar/usage), [Windows Progress bars](https://learn.microsoft.com/en-us/windows/win32/uxguide/progress-bars), [Apple HIG](https://developer.apple.com/design/human-interface-guidelines/progress-indicators.md), [GNOME HIG](https://developer.gnome.org/hig/patterns/feedback/progress-bars.html)

### Lesbarkeit und Gliederung (gilt überall)
- Jede Gruppe von Feldern ist ein `ctl:Section`: aufklappbar, per Tastatur bedienbar, Zustand bleibt gespeichert.
- Feine Trennlinien (`DividerBrush`) zwischen Abschnitten und Zeilen. Die Zeilen-Bausteine bringen sie mit. Nie zwei Linien direkt hintereinander: die letzte Zeile eines Abschnitts hat keine (Regel in `Styles.axaml`). Einfache Listen bekommen `ListBox Classes="rows"`.
- Scrollbereiche haben rechts Luft (16), damit die Scrollleiste nichts verdeckt.

### Popups und Dialoge (gilt für alle)
- OK/Cancel (bzw. Haupt- und Abbrechen-Button) stehen **immer linksbündig** unten, Haupt-Button zuerst.

### Eingaben
- Ein Klick irgendwo anders nimmt jedem Eingabefeld den Fokus (app-weit in `Services/FocusRelease.cs`, nichts pro View nötig).
- Werte, die man nicht tippt (Tastenkombinationen), sind keine Textfelder. Sie werden aufgenommen: klicken, "Press keys…", drücken. Esc oder Wegklicken bricht ab, Entf löscht.

### Einstellungen
- Bereiche links, Inhalt rechts, Aktionsleiste unten: OK und Cancel links, Reset All rechtsbündig (nur aktiv bei Änderungen).
- Zeilen: Name links, Wert rechts, rechts daneben Zurücksetzen (nur bei geänderten Werten).

## Shortcuts

- Standard-Tasten stehen in `config/shortcuts.toml`, die Liste der Befehle in `Services/Shortcuts.cs`. Nirgends sonst eine Taste fest eintragen (auch nicht als `InputGesture` im XAML).
- Wer Shortcuts ausführt, implementiert `IShortcutHandler`.
- Ändern kann der Nutzer sie in Settings > Shortcuts.

## Konfiguration (`config/*.toml`)

Ein Wert kommt in eine TOML-Datei, wenn er Aussehen, Bediengefühl oder eine technische Grenze ist und man daran drehen kann, ohne etwas kaputt zu machen.

| Datei | Inhalt |
|---|---|
| `theme.toml` | Farben, Schatten, Schriftart |
| `style.toml` | Größen, Abstände, Rundungen, Dauern |
| `behavior.toml` | Kamera, 2D-Ansicht, Bake-Pause, Timer |
| `limits.toml` | Kacheln, GPU-Puffer, Ports, Undo-Schritte, Bildgrößen |
| `shortcuts.toml` | Standard-Tasten |

- Im Code bleiben: Dateiformat, Layouts, die an Shader-Strukturen hängen (z. B. 12 Masken-Parameter), Aufbau der Fenster (XAML).
- Jede Zahl hat einen Kommentar mit dem erlaubten Bereich. Neuer Wert: Zeile in der TOML, Property mit `[In(min, max)]` in `Core/Config/AppConfig.cs`.
- Falsche oder fehlende Werte nennt die App beim Start (Datei, Schlüssel, Erlaubtes). Ein Test lädt alle Dateien.
- Dev-Build liest `config/` direkt: ändern, App neu starten. Release: neu bauen.

## Dateien

| Datei | Inhalt |
|---|---|
| `config/theme.toml` | Alle Farben (je `XColor` und `XBrush`), Schatten, Schriftart, Akzent-Auswahl |
| `config/style.toml` | Größen, Schriftgrößen, Abstände, Rundungen, Dauern |
| `Services/ConfigResources.cs` | Macht aus den beiden Dateien XAML-Ressourcen (`FontBody`, `SizeInput`, `RadiusControl` ...) |
| `Theme/Controls.axaml` | ControlThemes der Bausteine, CheckBox, ContextMenu, Menü-Farben |
| `Theme/Styles.axaml` | Globale Styles der Standard-Controls und Style-Klassen |
| `Services/AccentTheme.cs` | Akzentfarbe, 16 Varianten, setzt alle `Accent*`-Keys |
| `Controls/` | Bausteine |
| `Assets/icons/` | Lucide-Icons (lucide.dev, Lizenz ISC). Nichts selbst zeichnen |

## Bausteine

| Zweck | Baustein | Hinweis |
|---|---|---|
| Jeder Button, auch Toggle und Icon-Button | `ctl:AccentButton` | `Size` Small/Medium/Big, `Icon`, `Accent`, `IsFilled`, `IsToggle`, `IsBusy`, `IsDropdown` |
| Button mit Dropdown-Pfeil (Aktion links, Optionen rechts) | `ctl:AccentSplitButton` | `Content`, `Icon`, `Size`, `Accent`, `IsFilled`, `Click`, `Flyout` (MenuFlyout), `ArrowTip`. Links wirkt sofort, der Pfeil öffnet die Optionen |
| Jedes Dropdown | `ctl:AccentComboBox` | `Size`, `Icon`, `EnableSearch` |
| Erklärung oder Hinweis | `ctl:InfoTip` | `Text`, `Title`, `Kind` Info/Warning. Auch `Tip` an `ParameterRow` und `ChoiceField` |
| Icon | `ctl:LucideIcon` | Datei aus `Assets/icons` |
| Zahlenwert mit Slider | `ctl:ParameterRow` (normaler Slider plus kleines Zahlenfeld; `Classes="inline"` für die Werkzeugleiste) | `Label`, `Value`, `Minimum`, `Maximum`, `Tip`, `IsInteger` (ganze Zahlen, Slider rastet ein). Ein Drag ergibt einen Undo-Schritt. Zahlen, die nur Stufen haben (zum Beispiel Rays als 2er-Potenz), als `ChoiceField` |
| Farbwert | `ctl:ColorField` | `Label`, `Color`, `Hex`, `Error`, `IsAlphaEnabled`. Klick aufs Farbfeld öffnet den Color Picker (Rad, Helligkeit, Alpha, RGB/HSV, Hex). Nie einen eigenen Picker bauen |
| Bild-Datei (Textur-Parameter) | `ctl:TextureField` | `Label`, `Path`. Vorschau, Auswahl, Entfernen |
| Tastenkombination festlegen | `ctl:ShortcutField` | `Gesture`, `Captured`. Klick startet die Aufnahme, nie ein TextBox |
| Abschnitt in Panel oder Dialog (aufklappbar) | `ctl:Section` | `Title`, `StateKey`. Trennlinie, Pfeil, merkt sich zu/auf. Nie eine eigene Überschrift plus Inhalt bauen |
| Überschrift im Panel | `ctl:SectionHeader` | `Kind` Section (GROSS, 11, fett) oder Title |
| Kopfbalken eines Panels | `Border Classes="panelHeader"` | Titel `TextBlock Classes="title"`, rechts `AccentButton Classes="flat" Size="Small"` |
| Listenzeile | `ctl:ListRow` | `Title`, `Detail`, `ShowToggle`, `IsOn` |
| Auswahl mit Beschriftung | `ctl:ChoiceField` | `Label`, `ItemsSource`, `SelectedItem` |
| Ein/Aus mit Beschriftung | `ctl:ToggleField` | `Label`, `IsOn` |
| Mehrere Schalter in einer Reihe | `AccentButton IsToggle="True" Size="Small"` in `WrapPanel` | Zum Beispiel Kanäle eines Layers |
| Ein/Aus-Schalter | `ToggleButton Classes="pillToggle"` | Nie `ToggleSwitch` |

## Style-Klassen

| Klasse | Wofür |
|---|---|
| `Border.menuBar` | Menüleiste unter der Fenster-Titelleiste |
| `Border.overlayCard` | Schwebende Karte über dem Viewport |
| `Border.lockOverlay`, `Border.lockCard` | Sperre und Fortschrittskarte, solange ein langer Prozess läuft (Bake) |
| `TextBlock.muted` | Leiser Text für kurze Werte und Status, keine Erklärabsätze (dafür `InfoTip`) |
| `TextBlock.mono`, `ListBox.mono` | Monospace, 11 (Log, Perf) |
| `TextBox.compact` | Kleines Eingabefeld in Zeilen |
| `Border.shelfItem`, `TextBlock.shelfName` | Kachel und Name im Shelf (Library) |
| `Ellipse.brushCursor` | Pinsel-Kreis über dem Viewport |
| `Button.danger`, `Button.primary` | Nur für alte Fluent-Buttons. Neu immer `AccentButton` |

## Werte

- Schrift Inter, Grundgröße 12. Abschnittstitel 11 fett GROSS. Titel 13
- Radius: Karten 2, Eingaben, Dropdowns und Buttons 3
- Höhen: Small 26, Medium 32, Big 38. Elemente in einer Reihe sind gleich hoch
- Akzent Petrol `#007B7E` (wie das Logo). Eingeschaltete Schalter haben einen Strich unten (nie nur Farbe). Primär gefüllt mit Akzent, ein Primärbutton pro Bereich. Matt: keine farbigen Ränder; Auswahl = hellere Fläche (plus 2px Akzentstreifen in Listen); aktiver Chip grau, nur das aktive Werkzeug in Akzent
- Destruktiv: `Accent="{DynamicResource DangerColor}"`, nur für Löschen und Entfernen
- Dialoge sind echte Fenster, dunkel, Margin 20

## Was der Test verbietet (in `Views/`)

- Farbcodes wie `#112233`
- `Button`, `ToggleButton`, `RepeatButton`, `SplitButton`, `DropDownButton`, `ComboBox`, `ToggleSwitch`
- `<Style>`, `<Styles>`, `<ControlTheme>`, `.Styles>`, `.Resources>`
- `FontFamily=`, `CornerRadius=`, `BoxShadow=`

Außerdem dürfen `Styles.axaml` und `Controls.axaml` keine Farbcodes enthalten.

## Bekannte Ausnahmen

- `AccentButton.cs` berechnet Hover- und Textfarben aus der Akzentfarbe (Kontrast nach WCAG). Diese Grautöne stehen im Code
- `App.axaml`: `CustomAccentColor` für FluentAvalonia
- Schatten (`BoxShadow`) stehen als Text in den Theme-Dateien

## Toast

Kurze Rückmeldung ohne Klick (z. B. nach dem Speichern): `ToastHost.Show("…", ToastKind.Success|Info|Error)`. Dauer: `toast-ms` in `config/style.toml`. Kein Dialog für reine Erfolgsmeldungen.

## Masken-Auswahl
- Das Maskenfeld ist `ctl:MaskField` (Vorschau, Name, Kategorie). Im Modus `Effect` ist es der Knopf "Add effect".
- Ausgewählt wird immer im `MaskPickerPanel`: Kategorien links, Suche oben, Kacheln mit Graustufen-Vorschau. Kein Dropdown und kein Untermenü für Maskentypen.
- Vorschauen kommen aus `Services/MaskPreviews` (flache Ebene). Mesh und Paint zeigen ein Icon.
- Gemeinsame Regler liegen in den zugeklappten Sektionen "Adjust" und "Breakup".
