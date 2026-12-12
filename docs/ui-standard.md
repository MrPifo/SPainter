# UI-Standard

SPainter folgt dem UI-Standard von AditoHub. Ziel: wenige, wiederverwendbare Bausteine. Keine Einzellösungen pro View.
Der Test `UiRules` (Architektur-Tests) prüft die Regeln bei jedem Build in der CI.

## Grundregeln

1. Views setzen nur Bausteine und Tokens zusammen. Sie definieren kein eigenes Aussehen.
2. Farben stehen nur in `Theme/Tokens.axaml`. Überall sonst `{DynamicResource NameBrush}` oder `NameColor`.
3. Aussehen (Styles, Templates) steht nur in `Theme/Styles.axaml` und `Theme/Controls.axaml`.
4. Fehlt ein Baustein, wird er in `Controls/` gebaut und hier eingetragen. Nicht in der View nachbauen.
5. Eine Farbe hat immer dieselbe Bedeutung. Gleiche Funktion sieht überall gleich aus.
6. Oberfläche auf Englisch. Labels kurz und konkret.
7. Die App wirkt seriös: kein Fließtext in Panels und Dialogen. Eine Erklärung oder ein Hinweis steht nur da, wo er echten Mehrwert bringt, und dann als kleines (i)-Icon (`ctl:InfoTip`) mit Tooltip beim Hover. Nie als Absatz unter der Überschrift. Hinweise, die der Nutzer bemerken soll (zum Beispiel "Rebake nötig"), sind ein `InfoTip Kind="Warning"`, still und klein.
8. Tooltips sind kurz, in ganzen Sätzen und gut lesbar (max. 300 breit). Optional ein fetter Titel. Das Aussehen steht global in `Styles.axaml` (`ToolTip`).

## Dateien

| Datei | Inhalt |
|---|---|
| `Theme/Tokens.axaml` | Alle Farben (je `XColor` und `XBrush`), Schrift `MonoFont` |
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
| Zahlenwert mit Slider | `ctl:ParameterRow` | `Label`, `Value`, `Minimum`, `Maximum`, `Tip`, `IsInteger` (ganze Zahlen, Slider rastet ein). Ein Drag ergibt einen Undo-Schritt. Zahlen, die nur Stufen haben (zum Beispiel Rays als 2er-Potenz), als `ChoiceField` |
| Farbwert | `ctl:ColorField` | `Label`, `Color`, `Hex`, `Error`, `IsAlphaEnabled`. Klick aufs Farbfeld öffnet den Color Picker (Rad, Helligkeit, Alpha, RGB/HSV, Hex). Nie einen eigenen Picker bauen |
| Bild-Datei (Textur-Parameter) | `ctl:TextureField` | `Label`, `Path`. Vorschau, Auswahl, Entfernen |
| Überschrift im Panel | `ctl:SectionHeader` | `Kind` Section (GROSS, 11, fett) oder Title |
| Aktionsleiste oben im Panel | `ctl:PanelToolbar` | Darin `AccentButton Size="Small"` |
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
| `TextBox.compact` | Kleines Eingabefeld in Zeilen, auch Kürzel-Felder im Shortcut-Dialog |
| `Border.shelfItem`, `TextBlock.shelfName` | Kachel und Name im Shelf (Library) |
| `Ellipse.brushCursor` | Pinsel-Kreis über dem Viewport |
| `Button.danger`, `Button.primary` | Nur für alte Fluent-Buttons. Neu immer `AccentButton` |

## Werte

- Schrift Inter, Grundgröße 12. Abschnittstitel 11 fett GROSS. Titel 13
- Radius: Karten 2, Eingaben, Dropdowns und Buttons 3
- Höhen: Small 26, Medium 32, Big 38. Elemente in einer Reihe sind gleich hoch
- Akzent Teal `#009294`. Primär gefüllt mit Akzent, ein Primärbutton pro Bereich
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
