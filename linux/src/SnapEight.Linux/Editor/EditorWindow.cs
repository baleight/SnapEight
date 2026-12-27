using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SnapEight.App;
using SnapEight.Capture;
using SnapEight.Localization;
using SnapEight.Ocr;
using SnapEight.Output;
using Color = System.Drawing.Color;
using Point = System.Drawing.Point;

namespace SnapEight.Editor;

/// <summary>La finestra dell'editor: barra dei comandi, barra delle proprietà, colonna degli strumenti, superficie e barra di stato.</summary>
internal sealed class EditorWindow : Window
{
    private static readonly int[] ZoomLevels = [25, 50, 66, 75, 100, 200, 300, 400, 600];
    private static readonly (ToolKind Tool, Key Key)[] Tools =
    [
        (ToolKind.Select, Key.Escape), (ToolKind.Rect, Key.R), (ToolKind.Ellipse, Key.E), (ToolKind.Line, Key.L),
        (ToolKind.Arrow, Key.A), (ToolKind.Polyline, Key.P), (ToolKind.Freehand, Key.F), (ToolKind.Text, Key.T), (ToolKind.Bubble, Key.S),
        (ToolKind.Step, Key.I), (ToolKind.Highlight, Key.H), (ToolKind.Obfuscate, Key.O), (ToolKind.Magnifier, Key.G),
        (ToolKind.Brace, Key.B), (ToolKind.Stamp, Key.M),
    ];

    private readonly AppController _app;
    private readonly Surface _surface;
    private readonly ScrollViewer _scroll;
    private readonly Dictionary<ToolKind, UiButton> _toolButtons = [];
    /// <summary>Va a capo quando la finestra è stretta: nessuna proprietà resta nascosta.</summary>
    private readonly WrapPanel _props = new() { ItemSpacing = 8, LineSpacing = 4, Margin = new Thickness(14, 5, 8, 5), VerticalAlignment = VerticalAlignment.Center };

    private UiButton _undo = null!, _redo = null!, _cropAccept = null!, _cropCancel = null!, _shadow = null!, _bold = null!, _italic = null!;
    private UiButton _lineColor = null!, _fillColor = null!, _noFill = null!, _accentColor = null!, _presets = null!;
    private Painted _lineSwatch = null!, _fillSwatch = null!, _accentSwatch = null!, _stepIcon = null!;
    private TextBlock _toolName = null!, _thicknessLabel = null!, _sizeLabel = null!, _stepLabel = null!, _cornerLabel = null!, _magnifyLabel = null!;
    private NumericUpDown _thickness = null!, _fontSize = null!, _obfuscateSize = null!, _stepStart = null!, _corner = null!, _magnify = null!;
    private ComboBox _fontName = null!, _align = null!, _arrows = null!, _arrowShape = null!, _obfuscateMode = null!, _zoom = null!,
        _effect = null!, _bubbleShape = null!, _stepShape = null!, _stepFormat = null!;
    private TextBlock _sizeStatus = null!, _message = null!;
    private Flyout? _popup;
    private bool _ocrRunning;
    private readonly string _title;
    private string? _filePath;
    // Salvataggio automatico: parte poco dopo l'ultima modifica
    private readonly DispatcherTimer _autoSave = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private bool _saving, _closing, _closed, _discardChanges, _updating;
    private string? _savedPath;
    private string _stepLabelShown = "1";

    /// <param name="items">Gli oggetti letti da un PNG modificabile (<see cref="EditorProject"/>), di cui l'editor diventa proprietario.</param>
    public EditorWindow(AppController app, Bitmap image, string title, string? filePath, IReadOnlyList<Drawable>? items = null, int stepStart = 1)
    {
        _app = app;
        _title = string.IsNullOrWhiteSpace(title) ? L.T("editor.untitled") : title;
        _filePath = filePath;
        Ui.StyleWindow(this);
        MinWidth = 700;
        MinHeight = 480;

        _surface = new Surface(image) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (items is not null) _surface.LoadItems(items, stepStart);
        foreach (var (tool, values) in app.Settings.ToolDefaults)
        {
            if (Enum.TryParse(tool, out ToolKind kind)) _surface.ToolStyles[kind] = Style.FromDictionary(kind, values);
        }
        _surface.StateChanged += (_, _) =>
        {
            UpdateUi();
            ScheduleAutoSave();
        };
        _autoSave.Tick += (_, _) => AutoSaveTick();
        _surface.MenuRequested += (_, _) => ShowContextMenu();
        _surface.StampRequested += (_, _) => ShowStampPicker();
        _surface.CanvasGrown += (_, offset) => OnCanvasGrown(offset);
        _surface.StampScale = app.Settings.StampScale / 100f;
        _surface.CurrentStamp = app.Settings.RecentStamps.Select(StampRef.Decode).OfType<StampRef>().FirstOrDefault() is { Id.Length: > 0 } last ? last : null;

        _scroll = new ScrollViewer
        {
            Content = _surface, Background = AppTheme.Brush(AppTheme.Current.Canvas),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        _surface.Viewport = _scroll;
        _scroll.AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        _scroll.PointerPressed += (_, _) => _surface.Focus();

        Content = new DockPanel
        {
            Children = { BuildTopBar().Docked(Dock.Top), BuildPropertyBar().Docked(Dock.Top), BuildStatusBar().Docked(Dock.Bottom), BuildToolBar().Docked(Dock.Left), _scroll },
        };
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None);
        AddHandler(DragDrop.DropEvent, OnDrop);
        Opened += (_, _) => _surface.Focus();
        _surface.AttachedToVisualTree += (_, _) => FitWindowToImage();
        FitWindowToImage();
        UpdateUi();
    }

    // ---- costruzione delle barre -----------------------------------------------------------

    private static UiButton BarButton(string key, string symbol, Action action, string shortcut = "", bool text = false, Color? color = null, ButtonKind kind = ButtonKind.Flat)
    {
        string name = L.T(key);
        return new UiButton(kind == ButtonKind.Primary ? null : Painted.Symbol(symbol, 20, color ?? AppTheme.Current.Text), text ? name : null, action, kind)
            .Tip(shortcut.Length > 0 ? $"{name} ({shortcut})" : name);
    }

    private Border BuildTopBar()
    {
        var p = AppTheme.Current;
        StackPanel Row() => new() { Orientation = Orientation.Horizontal, Spacing = 4 };
        // A sinistra: cronologia, strumenti sull'immagine, inserimenti
        var left = Row();
        _undo = BarButton("editor.undo", Symbols.Undo, _surface.Undo, "Ctrl+Z");
        _redo = BarButton("editor.redo", Symbols.Redo, _surface.Redo, "Ctrl+Y");
        var crop = _toolButtons[ToolKind.Crop] = BarButton("editor.crop", Symbols.Crop, () => _surface.Tool = ToolKind.Crop, "C");
        var cutOut = _toolButtons[ToolKind.CutOut] = BarButton("editor.cutOut", Symbols.Cut, () => _surface.Tool = ToolKind.CutOut).Tip(L.T("editor.cutOutTip"));
        _cropAccept = BarButton("editor.cropApply", Symbols.Check, ApplyImageTool, L.T("key.enter"), color: p.Accent);
        _cropCancel = BarButton("editor.cropCancel", Symbols.Close, CancelImageTool, "Esc", color: p.Danger);
        var insert = BarButton("editor.insertImage", Symbols.Image, () => _ = InsertImageAsync(), text: true);
        var ocr = BarButton("editor.ocr", Symbols.TextScan, () => _ = RecognizeTextAsync(), "Ctrl+T", text: true);
        left.Children.AddRange(
        [
            _undo, _redo, Ui.Separator(), crop, cutOut, _cropAccept, _cropCancel,
            BarButton("editor.resize", Symbols.Resize, () => _ = ResizeImageAsync(), "Z"),
            BarButton("editor.rotateLeft", Symbols.RotateLeft, () => _surface.RotateImage(false), "Ctrl+,"),
            BarButton("editor.rotateRight", Symbols.RotateRight, () => _surface.RotateImage(true), "Ctrl+."),
            BarButton("editor.border", Symbols.Border, () => _ = AddBorderAsync(), "Ctrl+B"),
            Ui.Separator(),
            insert, ocr,
        ]);

        // A destra: i salvataggi e, per ultima, l'azione principale piena d'accento
        var right = Row();
        var saveAs = new UiButton(null, L.T("editor.saveAs"), () => _ = SaveAsync(true), ButtonKind.Standard).Tip(L.T("editor.saveAs") + " (Ctrl+Shift+S)");
        var saveAsIcon = BarButton("editor.saveAs", Symbols.SaveAs, () => _ = SaveAsync(true), "Ctrl+Shift+S");
        right.Children.AddRange(
        [
            BarButton("editor.copy", Symbols.Copy, () => _ = CopyImageAsync(), "Ctrl+Shift+C"),
            BarButton("editor.saveExit", Symbols.Save, () => _ = SaveThenCloseAsync(), "Ctrl+Shift+" + L.T("key.enter")),
            saveAs, saveAsIcon,
            new UiButton(null, L.T("editor.copyExit"), () => _ = SaveThenCloseAsync(copy: true), ButtonKind.Primary).Tip($"{L.T("editor.copyExit")} (Ctrl+{L.T("key.enter")})"),
        ]);
        // Affiancata ad altre finestre può essere stretta: prima spariscono le scritte, poi "Salva con nome" diventa un'icona
        SizeChanged += (_, e) =>
        {
            insert.Label!.IsVisible = ocr.Label!.IsVisible = e.NewSize.Width >= 1010;
            saveAs.IsVisible = e.NewSize.Width >= 880;
            saveAsIcon.IsVisible = !saveAs.IsVisible;
        };
        return new Border
        {
            Height = 48, Background = AppTheme.Brush(p.Bar), Padding = new Thickness(10, 0), ClipToBounds = true,
            Child = new DockPanel { Children = { right.Docked(Dock.Right), left } },
        };
    }

    private Border BuildToolBar()
    {
        var p = AppTheme.Current;
        var column = new StackPanel { Spacing = 1, Margin = new Thickness(7, 7, 7, 7) };
        foreach (var (tool, key) in Tools)
        {
            var kind = tool;
            var icon = Painted.Picture(20, size => ToolIcon(kind, size, p.Text));
            if (tool == ToolKind.Step) _stepIcon = icon;
            string tip = $"{L.T("tool." + tool)} ({(key == Key.Escape ? "Esc" : key.ToString())})";
            var button = new UiButton(icon, null, () => OnToolClick(kind, false), back: p.Layer, bar: true) { Width = 34, Height = 34 }
                .Tip(Style.HasPresets(tool) ? tip + "\n" + L.T("preset.tip") : tip);
            // Il tasto destro apre gli stili rapidi
            button.PointerReleased += (_, e) =>
            {
                if (e.InitialPressMouseButton == MouseButton.Right) OnToolClick(kind, true);
            };
            _toolButtons[tool] = button;
            column.Children.Add(button);
        }
        // Con la finestra bassa la colonna scorre
        return new Border
        {
            Background = AppTheme.Brush(p.Layer), Width = 48,
            Child = new ScrollViewer { Content = column, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden },
        };
    }

    private Bitmap ToolIcon(ToolKind tool, int size, Color ink)
    {
        var icon = Icons.Tool(tool, size, ink, _stepLabelShown);
        return Style.HasPresets(tool) ? Icons.MarkCorner(icon, ink) : icon;
    }

    /// <summary>Il nome di uno strumento senza le istruzioni tra parentesi del suggerimento.</summary>
    private static string ToolName(ToolKind tool)
    {
        string name = L.T(tool switch { ToolKind.Crop => "editor.crop", ToolKind.CutOut => "editor.cutOut", ToolKind.Image => "editor.insertImage", _ => "tool." + tool });
        int extra = name.IndexOf(" (", StringComparison.Ordinal);
        return extra > 0 ? name[..extra] : name;
    }

    /// <summary>Clic su uno strumento: lo sceglie; se è già attivo o col tasto destro apre gli stili rapidi. Il timbro apre il selettore.</summary>
    private void OnToolClick(ToolKind tool, bool right)
    {
        if (tool == ToolKind.Stamp)
        {
            ShowStampPicker();
            return;
        }
        if (right && !Style.HasPresets(tool)) return;
        if (Style.HasPresets(tool) && (right || _surface.Tool == tool))
        {
            if (_surface.Tool != tool && _surface.Selection.All(item => item.Kind != tool)) _surface.Tool = tool;
            ShowPresetPanel(tool);
            return;
        }
        _surface.Tool = tool;
        _surface.Focus();
    }

    private NumericUpDown AddNumber(string labelKey, int min, int max, Action<int> changed, out TextBlock label)
    {
        label = Ui.Text(L.T(labelKey), AppTheme.Current.Muted);
        var box = Ui.Number(min, max, min);
        box.ValueChanged += (_, _) =>
        {
            if (!_updating && box.Value is { } value) changed((int)value);
        };
        // Nome e casella vanno a capo insieme
        label.Margin = new Thickness(0, 0, 8, 0);
        var pair = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, box } };
        pair.Bind(IsVisibleProperty, box.GetObservable(IsVisibleProperty));
        _props.Children.Add(pair);
        return box;
    }

    private ComboBox AddCombo(IEnumerable<string> items, double width, Action<int> changed)
    {
        var combo = Ui.Combo(items, width);
        combo.SelectionChanged += (_, _) =>
        {
            if (_updating || combo.SelectedIndex < 0) return;
            changed(combo.SelectedIndex);
            FocusSurface();
        };
        _props.Children.Add(combo);
        return combo;
    }

    /// <summary>Dopo la chiusura di una tendina, che altrimenti si riprenderebbe il fuoco.</summary>
    private void FocusSurface() => Dispatcher.UIThread.Post(() => _surface.Focus(), DispatcherPriority.Background);

    private UiButton AddColor(string key, out Painted swatch, Action click)
    {
        swatch = new Painted(18, 18, (_, _) => { });
        var button = new UiButton(swatch, L.T(key), click, back: AppTheme.Current.Layer).Tip(L.T(key));
        _props.Children.Add(button);
        return button;
    }

    private UiButton AddToggle(string text, string tip, Action<bool> changed)
    {
        UiButton button = null!;
        button = new UiButton(null, text, () =>
        {
            button.Checked = !button.Checked;
            changed(button.Checked);
        }, back: AppTheme.Current.Layer) { MinWidth = 32 };
        if (tip.Length > 0) button.Tip(tip);
        _props.Children.Add(button);
        return button;
    }

    private Border BuildPropertyBar()
    {
        var p = AppTheme.Current;
        _toolName = Ui.Text("", bold: true);
        _props.Children.Add(_toolName);

        _lineColor = AddColor("prop.line", out _lineSwatch, () => _ = PickColorAsync(CurrentStyle().Line, c => _surface.ChangeStyle("line", s => s.Line = c)));
        _fillColor = AddColor("prop.fill", out _fillSwatch, () => _ = PickColorAsync(CurrentStyle().Fill, c => _surface.ChangeStyle("fill", s => s.Fill = c)));
        _noFill = new UiButton(Painted.Picture(18, size => Icons.ColorSwatch(size, Color.Transparent, false)), null,
            () => _surface.ChangeStyle("fill", s => s.Fill = Color.Transparent), back: p.Layer).Tip(L.T("prop.noFill"));
        _props.Children.Add(_noFill);

        _thickness = AddNumber("prop.thickness", 0, 50, v => _surface.ChangeStyle("thickness", s => s.Thickness = v), out _thicknessLabel);
        _shadow = AddToggle(L.T("prop.shadow"), "", on => _surface.ChangeStyle("shadow", s => s.Shadow = on));

        _fontName = Ui.Combo([], 140);
        _fontName.DropDownOpened += (_, _) =>
        {
            // L'elenco dei caratteri si legge solo quando l'utente apre la tendina
            if (_fontName.ItemCount > 1) return;
            string? current = _fontName.SelectedItem as string;
            _updating = true;
            _fontName.ItemsSource = current is null || Fonts.Families.Contains(current) ? Fonts.Families : [current, .. Fonts.Families];
            _fontName.SelectedItem = current;
            _updating = false;
        };
        _fontName.SelectionChanged += (_, _) =>
        {
            if (_updating || _fontName.SelectedItem is not string name) return;
            _surface.ChangeStyle("font", s => s.FontName = name);
            FocusSurface();
        };
        _props.Children.Add(_fontName);
        _fontSize = AddNumber("prop.fontSize", 4, 200, v => _surface.ChangeStyle("fontSize", s => s.FontSize = v), out var fontSizeLabel);
        fontSizeLabel.IsVisible = false;
        _bold = AddToggle(L.Language == "it" ? "G" : "B", L.T("prop.bold"), on => _surface.ChangeStyle("bold", s => s.Bold = on));
        _bold.Label!.FontWeight = FontWeight.Bold;
        _italic = AddToggle(L.Language == "it" ? "C" : "I", L.T("prop.italic"), on => _surface.ChangeStyle("italic", s => s.Italic = on));
        _italic.Label!.FontStyle = Avalonia.Media.FontStyle.Italic;
        _align = AddCombo([L.T("prop.alignLeft"), L.T("prop.alignCenter"), L.T("prop.alignRight")], 112, i => _surface.ChangeStyle("align", s => s.HAlign = (StringAlignment)i));

        _effect = AddCombo([L.T("prop.effectNone"), L.T("prop.effectOutline"), L.T("prop.effectShadow"), L.T("prop.effectGlow")], 130,
            i => _surface.ChangeStyle("effect", s => s.Effect = (TextEffect)i));
        _accentColor = AddColor("prop.accent", out _accentSwatch, () => _ = PickColorAsync(CurrentStyle().Accent, c => _surface.ChangeStyle("accent", s => s.Accent = c)));
        _corner = AddNumber("prop.corner", 0, 100, v => _surface.ChangeStyle("corner", s => s.CornerRadius = v), out _cornerLabel);

        _arrows = AddCombo([L.T("prop.arrowNone"), L.T("prop.arrowEnd"), L.T("prop.arrowStart"), L.T("prop.arrowBoth")], 140,
            i => _surface.ChangeStyle("arrows", s => s.Arrows = (ArrowHeads)i));
        _arrowShape = AddCombo([L.T("prop.arrowClassic"), L.T("prop.arrowTapered"), L.T("prop.arrowBlock")], 120,
            i => _surface.ChangeStyle("arrowShape", s => s.ArrowShape = (ArrowShape)i));
        _bubbleShape = AddCombo([L.T("prop.bubbleRounded"), L.T("prop.bubbleRect"), L.T("prop.bubbleEllipse"), L.T("prop.bubbleLabel")], 130,
            i => _surface.ChangeStyle("bubble", s => s.Bubble = (BubbleShape)i));
        _stepShape = AddCombo([L.T("prop.stepCircle"), L.T("prop.stepSquare"), L.T("prop.stepPin"), L.T("prop.stepPlain")], 130,
            i => _surface.ChangeStyle("stepShape", s => s.StepShape = (StepShape)i));
        _stepFormat = AddCombo([L.T("prop.stepNumbers"), L.T("prop.stepLetters")], 96, i => _surface.ChangeStyle("stepFormat", s => s.StepFormat = (StepFormat)i));
        _magnify = AddNumber("prop.magnify", 2, 8, v => _surface.ChangeStyle("magnify", s => s.Magnify = v), out _magnifyLabel);

        _obfuscateMode = AddCombo([L.T("prop.pixelate"), L.T("prop.blur")], 116, i => _surface.ChangeStyle("mode", s => s.Mode = (ObfuscateMode)i));
        _obfuscateSize = AddNumber("prop.size", 2, 60, v => _surface.ChangeStyle("obfuscateSize", s =>
        {
            if (s.Mode == ObfuscateMode.Pixelate) s.PixelSize = v;
            else s.BlurRadius = v;
        }), out _sizeLabel);

        _stepStart = AddNumber("prop.stepStart", 0, 999, v =>
        {
            _surface.StepStart = v;
            _surface.Invalidate();
            UpdateUi();
        }, out _stepLabel);

        // A destra: gli stili rapidi dello strumento (lo stesso pannello del secondo clic sullo strumento)
        _presets = new UiButton(null, L.T("preset.title"), () =>
        {
            var tool = PresetTarget();
            if (Style.HasPresets(tool)) ShowPresetPanel(tool);
        }, ButtonKind.Standard) { Margin = new Thickness(8, 5, 12, 5), VerticalAlignment = VerticalAlignment.Top };
        var bar = new Border
        {
            Height = 44, Background = AppTheme.Brush(p.Layer), BorderBrush = AppTheme.Brush(p.Line), BorderThickness = new Thickness(0, 1),
            Child = new DockPanel
            {
                Children =
                {
                    _presets.Docked(Dock.Right),
                    _props,
                },
            },
        };
        // L'altezza dipende solo dalla larghezza della finestra, mai dallo strumento: se la barra crescesse scegliendo un
        // oggetto, l'immagine si sposterebbe sotto il mouse
        SizeChanged += (_, e) =>
        {
            bar.Height = e.NewSize.Width >= 1430 ? 44 : 80;
            _lineColor.Label!.IsVisible = _fillColor.Label!.IsVisible = _accentColor.Label!.IsVisible = e.NewSize.Width >= 1000;
        };
        return bar;
    }

    private Border BuildStatusBar()
    {
        var p = AppTheme.Current;
        _sizeStatus = Ui.Text("", p.Muted, 12);
        _message = Ui.Text("", p.Muted, 12);
        _message.Margin = new Thickness(16, 0);
        _message.TextTrimming = TextTrimming.CharacterEllipsis;
        _message.PointerPressed += (_, _) =>
        {
            if (_savedPath is not { } path) return;
            var menu = new MenuFlyout { Placement = PlacementMode.Top };
            menu.Items.Add(Ui.Item(L.T("editor.copyPath"), () => _ = Output.Clipboard.SetTextAsync(path)));
            menu.Items.Add(Ui.Item(L.T("editor.openFolder"), () => _ = Destinations.ShowInFolderAsync(path)));
            menu.ShowAt(_message);
        };
        _zoom = Ui.Combo([.. ZoomLevels.Select(z => $"{z}%"), L.T("editor.zoomFit")], 100);
        _zoom.Height = _zoom.MinHeight = 24;
        _zoom.FontSize = 12;
        _zoom.SelectionChanged += (_, _) =>
        {
            if (_updating || _zoom.SelectedIndex < 0) return;
            if (_zoom.SelectedIndex == ZoomLevels.Length) ZoomToFit();
            else _surface.Zoom = ZoomLevels[_zoom.SelectedIndex] / 100f;
            FocusSurface();
        };
        return new Border
        {
            Height = 30, Background = AppTheme.Brush(p.Bar), Padding = new Thickness(12, 0, 8, 0),
            Child = new DockPanel { Children = { _zoom.Docked(Dock.Right), _sizeStatus.Docked(Dock.Left), _message } },
        };
    }

    // ---- stato dell'interfaccia ------------------------------------------------------------

    private Style CurrentStyle() =>
        _surface.Selection.Count > 0 ? _surface.Selection[0].Style : _surface.ToolStyles[_surface.Tool];

    private static StyleProps UsesOf(ToolKind tool) => tool switch
    {
        ToolKind.Rect => StyleProps.Line | StyleProps.Fill | StyleProps.Thickness | StyleProps.Shadow | StyleProps.Corner,
        ToolKind.Ellipse => StyleProps.Line | StyleProps.Fill | StyleProps.Thickness | StyleProps.Shadow,
        ToolKind.Line or ToolKind.Freehand or ToolKind.Brace => StyleProps.Line | StyleProps.Thickness | StyleProps.Shadow,
        ToolKind.Arrow => StyleProps.Line | StyleProps.Thickness | StyleProps.Shadow | StyleProps.Arrow | StyleProps.ArrowShape,
        ToolKind.Polyline => StyleProps.Line | StyleProps.Fill | StyleProps.Thickness | StyleProps.Shadow | StyleProps.Arrow,
        ToolKind.Text => StyleProps.Line | StyleProps.Fill | StyleProps.Thickness | StyleProps.Font | StyleProps.Corner | StyleProps.TextEffect,
        ToolKind.Bubble => StyleProps.Line | StyleProps.Fill | StyleProps.Thickness | StyleProps.Font | StyleProps.Shadow | StyleProps.BubbleShape,
        ToolKind.Step => StyleProps.Line | StyleProps.Fill | StyleProps.StepShape,
        ToolKind.Highlight => StyleProps.Fill,
        ToolKind.Obfuscate => StyleProps.Obfuscate,
        ToolKind.Magnifier => StyleProps.Line | StyleProps.Thickness | StyleProps.Shadow | StyleProps.Magnify,
        _ => StyleProps.None,
    };

    private void UpdateUi()
    {
        // Il suggerimento dei timbri vale solo finché lo strumento è attivo
        if (_surface.Tool != ToolKind.Stamp && _message.Text == L.T("stamp.hint")) ShowMessage("", null);
        _updating = true;
        try
        {
            // Proprietà in comune tra gli oggetti selezionati; senza selezione, quelle dello strumento
            var uses = _surface.Selection.Count > 0
                ? _surface.Selection.Select(item => item.Uses).Aggregate((a, b) => a & b)
                : UsesOf(_surface.Tool);
            var style = CurrentStyle();
            void Show(StyleProps prop, params Control[] controls)
            {
                foreach (var control in controls) control.IsVisible = uses.HasFlag(prop);
            }
            Show(StyleProps.Line, _lineColor);
            Show(StyleProps.Fill, _fillColor, _noFill);
            Show(StyleProps.Thickness, _thicknessLabel, _thickness);
            Show(StyleProps.Shadow, _shadow);
            Show(StyleProps.Font, _fontName, _fontSize, _bold, _italic, _align);
            Show(StyleProps.Arrow, _arrows);
            Show(StyleProps.ArrowShape, _arrowShape);
            Show(StyleProps.Corner, _cornerLabel, _corner);
            Show(StyleProps.TextEffect, _effect, _accentColor);
            if (style.Effect == TextEffect.None) _accentColor.IsVisible = false;
            Show(StyleProps.BubbleShape, _bubbleShape);
            Show(StyleProps.StepShape, _stepShape, _stepFormat);
            Show(StyleProps.Magnify, _magnifyLabel, _magnify);
            Show(StyleProps.Obfuscate, _obfuscateMode, _sizeLabel, _obfuscateSize);
            _stepLabel.IsVisible = _stepStart.IsVisible = _surface.Tool == ToolKind.Step || _surface.Selection.Any(item => item is StepDrawable);

            static void Paint(Painted swatch, Color color, bool outline) => swatch.Repaint((g, s) =>
            {
                using var bitmap = Icons.ColorSwatch(s.Width, color, outline);
                g.DrawImage(bitmap, 0, 0);
            });
            Paint(_lineSwatch, style.Line, true);
            Paint(_fillSwatch, style.Fill, false);
            Paint(_accentSwatch, style.Accent, false);
            static void Set(NumericUpDown box, int value) => box.Value = Math.Clamp(value, (int)box.Minimum, (int)box.Maximum);
            Set(_corner, style.CornerRadius);
            Set(_magnify, style.Magnify);
            Set(_thickness, style.Thickness);
            Set(_fontSize, (int)Math.Round(style.FontSize));
            Set(_obfuscateSize, style.Mode == ObfuscateMode.Pixelate ? style.PixelSize : style.BlurRadius);
            Set(_stepStart, _surface.StepStart);
            _effect.SelectedIndex = (int)style.Effect;
            _arrowShape.SelectedIndex = (int)style.ArrowShape;
            _bubbleShape.SelectedIndex = (int)style.Bubble;
            _stepShape.SelectedIndex = (int)style.StepShape;
            _stepFormat.SelectedIndex = (int)style.StepFormat;
            _align.SelectedIndex = (int)style.HAlign;
            _arrows.SelectedIndex = (int)style.Arrows;
            _obfuscateMode.SelectedIndex = (int)style.Mode;
            _shadow.Checked = style.Shadow;
            _bold.Checked = style.Bold;
            _italic.Checked = style.Italic;
            if (_fontName.ItemsSource is not IEnumerable<string> names || !names.Contains(style.FontName)) _fontName.ItemsSource = new List<string> { style.FontName };
            _fontName.SelectedItem = style.FontName;

            // Lo strumento attivo si riconosce dal fondo e dalla barretta d'accento: l'icona non cambia colore
            foreach (var (tool, button) in _toolButtons) button.Checked = tool == _surface.Tool;
            var shown = PresetTarget();
            _toolName.Text = ToolName(shown);
            _presets.IsVisible = Style.HasPresets(shown);
            _undo.IsEnabled = _surface.CanUndo;
            _redo.IsEnabled = _surface.CanRedo;
            _cropAccept.IsVisible = _cropCancel.IsVisible = _surface.Tool is ToolKind.Crop or ToolKind.CutOut;
            _cropAccept.IsEnabled = _surface.Tool == ToolKind.CutOut ? _surface.CanApplyCutOut : _surface.CropArea is not null;
            _cropCancel.Tip(L.T(_surface.Tool == ToolKind.CutOut ? "editor.cutOutCancel" : "editor.cropCancel") + " (Esc)");

            string next = StepDrawable.Label(_surface.NextStepNumber, _surface.ToolStyles[ToolKind.Step].StepFormat);
            if (next != _stepLabelShown)
            {
                _stepLabelShown = next;
                _stepIcon.Invalidate();
            }

            _sizeStatus.Text = $"{_surface.Image.Width} × {_surface.Image.Height} px";
            int percent = (int)Math.Round(_surface.Zoom * 100);
            _zoom.SelectedIndex = Array.IndexOf(ZoomLevels, percent);
            _zoom.PlaceholderText = percent + "%";
            Title = $"{_title}{(_surface.Modified ? " *" : "")} – SnapEight";
        }
        finally
        {
            _updating = false;
        }
    }

    private async Task PickColorAsync(Color current, Action<Color> apply)
    {
        if (await Dialogs.AskColorAsync(this, current, _app.Settings.RecentColors) is { } color) apply(color);
        _surface.Focus();
    }

    // ---- layout e zoom ---------------------------------------------------------------------

    /// <summary>Lo spazio attorno all'immagine: colonna degli strumenti e margine, barre e margine.</summary>
    private const double ChromeWidth = 48 + 24, ChromeHeight = 48 + 44 + 30 + 24;

    /// <summary>
    /// La misura iniziale, per le finestre fluttuanti: i compositor a mosaico decidono da soli. La scala del monitor si
    /// conosce solo quando la finestra esiste, quindi si richiama anche allora.
    /// </summary>
    private void FitWindowToImage()
    {
        if (IsVisible && WindowState != WindowState.Normal) return;
        double scale = _surface.Scaling;
        var area = Screens.Primary?.WorkingArea.Size ?? new PixelSize(1920, 1080);
        double maxW = area.Width / scale * 0.9, maxH = area.Height / scale * 0.9;
        double w = Math.Clamp(_surface.Image.Width / scale + ChromeWidth, Math.Min(980, maxW), maxW);
        double h = Math.Clamp(_surface.Image.Height / scale + ChromeHeight, Math.Min(660, maxH), maxH);
        if (!_app.Settings.EditorFitWindowToImage) (w, h) = (Math.Max(w, maxW * 0.78), Math.Max(h, maxH * 0.78));
        (Width, Height) = (w, h);
    }

    /// <summary>La tela si è allargata: lo scorrimento compensa lo spostamento del contenuto, così ciò che si guardava resta fermo.</summary>
    private void OnCanvasGrown(Point offset)
    {
        var position = _scroll.Offset;
        double k = _surface.Zoom / _surface.Scaling;
        Dispatcher.UIThread.Post(() => _scroll.Offset = new Vector(position.X + offset.X * k, position.Y + offset.Y * k), DispatcherPriority.Loaded);
    }

    private void ZoomToFit()
    {
        double w = _scroll.Bounds.Width * _surface.Scaling - 8, h = _scroll.Bounds.Height * _surface.Scaling - 8;
        _surface.Zoom = (float)Math.Min(w / _surface.Image.Width, h / _surface.Image.Height);
    }

    private void ZoomStep(int direction)
    {
        int percent = (int)Math.Round(_surface.Zoom * 100);
        int next = direction > 0
            ? ZoomLevels.FirstOrDefault(z => z > percent, ZoomLevels[^1])
            : ZoomLevels.LastOrDefault(z => z < percent, ZoomLevels[0]);
        _surface.Zoom = next / 100f;
    }

    private double _wheel;

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        e.Handled = true;
        // Il touchpad manda tante frazioni di scatto: si cambia livello a ogni scatto intero
        _wheel += e.Delta.Y;
        if (Math.Abs(_wheel) < 1) return;
        ZoomStep(Math.Sign(_wheel));
        _wheel = 0;
    }

    // ---- comandi ---------------------------------------------------------------------------

    private void RememberToolStyles()
    {
        foreach (var (tool, style) in _surface.ToolStyles) _app.Settings.ToolDefaults[tool.ToString()] = style.ToDictionary();
        _app.Settings.Save();
    }

    private async Task<bool> CopyImageAsync()
    {
        try
        {
            using var image = _surface.Render();
            await ImageWriter.CopyToClipboardAsync(image);
            if (!_closed) ShowMessage(L.T("editor.copied"), null);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Copia negli appunti fallita", ex);
            if (!_closed) await Dialogs.MessageAsync(this, ex.Message, L.T("dest.failed"));
            return false;
        }
    }

    private void ScheduleAutoSave()
    {
        if (!_surface.Modified || _closing) return;
        _autoSave.Stop();
        _autoSave.Start();
    }

    private void AutoSaveTick()
    {
        _autoSave.Stop();
        if (!_surface.Modified || _closing || _closed) return;
        // Mentre si scrive o si trascina si aspetta: il salvataggio chiuderebbe la casella di testo
        if (_saving || _surface.IsBusy)
        {
            _autoSave.Start();
            return;
        }
        _ = SaveAsync(false, auto: true);
    }

    /// <param name="auto">Salvataggio automatico: un errore si mostra nella barra di stato, senza finestre.</param>
    /// <returns>true se l'immagine è stata salvata.</returns>
    private async Task<bool> SaveAsync(bool askName, bool auto = false)
    {
        if (_saving) return false;
        _saving = true;
        try
        {
            using var image = _surface.Render();
            int version = _surface.ChangeCount;
            // Gli oggetti vanno nel PNG: riaprendo il file restano modificabili
            byte[]? project = _surface.Items.Count > 0 ? EditorProject.Serialize(_surface.Image, _surface.Items, _surface.StepStart) : null;
            string? path;
            if (askName)
            {
                path = await Destinations.SaveAsAsync(image, Path.GetFileNameWithoutExtension(_filePath) ?? FileNameTemplate.Sanitize(_title), _app, null, project, this);
            }
            else if (_filePath is not null)
            {
                string target = EditablePath(_filePath);
                int quality = _app.Settings.JpegQuality;
                await Task.Run(() => ImageWriter.Save(image, target, quality, project));
                path = target;
            }
            else
            {
                using var capture = new CaptureResult(new Bitmap(image), _title == L.T("editor.untitled") ? "" : _title, "", DateTime.Now);
                path = await Destinations.SaveToFolderAsync(capture, _app, project, png: true, owner: this);
            }
            if (path is null || _closed) return false;
            _filePath = path;
            // Una modifica fatta durante il salvataggio resta da salvare
            if (_surface.ChangeCount == version) _surface.Modified = false;
            else ScheduleAutoSave();
            ShowMessage(L.T("editor.savedIn", path), path);
            UpdateUi();
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Salvataggio dall'editor fallito", ex);
            if (auto) ShowMessage(L.T("dest.failed") + ": " + ex.Message, null);
            else await Dialogs.MessageAsync(this, ex.Message, L.T("dest.failed"));
            return false;
        }
        finally
        {
            _saving = false;
        }
    }

    /// <summary>Salvataggio sincrono, quando la sessione si chiude e non c'è tempo per attendere.</summary>
    private void SaveNow()
    {
        try
        {
            using var image = _surface.Render();
            byte[]? project = _surface.Items.Count > 0 ? EditorProject.Serialize(_surface.Image, _surface.Items, _surface.StepStart) : null;
            string path = _filePath is not null
                ? EditablePath(_filePath)
                : FileNameTemplate.NextFreePath(Path.Combine(_app.Settings.EffectiveOutputFolder, FileNameTemplate.Sanitize(_title) + ".png"));
            ImageWriter.Save(image, path, _app.Settings.JpegQuality, project);
            _filePath = path;
            _surface.Modified = false;
        }
        catch (Exception ex)
        {
            Log.Error("Salvataggio alla chiusura fallito", ex);
        }
    }

    /// <summary>
    /// Dove salvare un file aperto: Salva scrive sempre PNG. Un file di un altro formato (JPG, BMP…) resta com'è
    /// e accanto nasce il PNG con lo stesso nome (o con un numero, se esiste già).
    /// </summary>
    internal static string EditablePath(string path)
    {
        if (Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase)) return path;
        string png = Path.ChangeExtension(path, ".png");
        return File.Exists(png) ? FileNameTemplate.NextFreePath(png) : png;
    }

    private void ShowMessage(string text, string? savedPath)
    {
        _savedPath = savedPath;
        _message.Text = text;
        _message.Foreground = AppTheme.Brush(savedPath is null ? AppTheme.Current.Muted : AppTheme.Current.Accent);
        _message.Cursor = savedPath is null ? null : new Cursor(StandardCursorType.Hand);
    }

    private async Task ResizeImageAsync()
    {
        if (await Dialogs.AskSizeAsync(this, _surface.Image.Size) is { } size && size != _surface.Image.Size) _surface.ResizeImage(size.Width, size.Height);
        _surface.Focus();
    }

    private async Task AddBorderAsync()
    {
        if (await Dialogs.AskBorderAsync(this, Color.Black, _app.Settings.RecentColors) is { } border) _surface.AddBorder(border.Thickness, border.Color);
        _surface.Focus();
    }

    private async Task InsertImageAsync()
    {
        await InsertFilesAsync(await Dialogs.OpenImagesAsync(this, true));
        _surface.Focus();
    }

    private async Task InsertFilesAsync(IEnumerable<string> files)
    {
        foreach (string file in files)
        {
            try
            {
                _surface.AddImage(ImageWriter.Load(file), _surface.VisibleCenter());
            }
            catch (Exception ex)
            {
                Log.Error("Immagine da inserire non leggibile: " + file, ex);
                await Dialogs.MessageAsync(this, ex.Message, L.T("dest.failed"));
            }
        }
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().Where(ImageWriter.IsImageFile).ToList();
        if (files is { Count: > 0 }) _ = InsertFilesAsync(files);
    }

    // ---- stili rapidi ----------------------------------------------------------------------

    private List<Style> PresetsFor(ToolKind tool) =>
        _app.Settings.ToolPresets.TryGetValue(tool.ToString(), out var saved)
            ? saved.ConvertAll(values => Style.FromDictionary(tool, values))
            : Style.DefaultPresets(tool);

    private void SavePresets(ToolKind tool, List<Style> presets)
    {
        _app.Settings.ToolPresets[tool.ToString()] = presets.ConvertAll(p => p.ToDictionary());
        _app.Settings.Save();
    }

    /// <summary>Lo strumento a cui si riferiscono i tasti 1–9: quello degli oggetti selezionati, se sono tutti dello stesso tipo.</summary>
    private ToolKind PresetTarget()
    {
        var kinds = _surface.Selection.Select(item => item.Kind).Distinct().ToList();
        return kinds.Count == 1 ? kinds[0] : _surface.Tool;
    }

    private void ShowPopup(Control content, ToolKind tool)
    {
        _popup?.Hide();
        var popup = _popup = new Flyout { Content = content, Placement = PlacementMode.RightEdgeAlignedTop };
        popup.Closed += (_, _) => _surface.Focus();
        popup.ShowAt(_toolButtons.TryGetValue(tool, out var button) ? button : _presets);
    }

    private void ShowPresetPanel(ToolKind tool)
    {
        _surface.CommitText();
        var panel = new PresetPanel(tool, PresetsFor(tool),
            () => _surface.Selection.FirstOrDefault(item => item.Kind == tool)?.Style ?? _surface.ToolStyles[tool],
            preset => _surface.ApplyPreset(tool, preset),
            presets => SavePresets(tool, presets),
            (int)Math.Round(96 * _surface.Scaling));
        panel.CloseRequested += (_, _) => _popup?.Hide();
        ShowPopup(panel, tool);
    }

    private void ApplyPresetNumber(int number)
    {
        var tool = PresetTarget();
        if (!Style.HasPresets(tool)) return;
        var presets = PresetsFor(tool);
        if (number > presets.Count) return;
        _surface.ApplyPreset(tool, presets[number - 1]);
        ShowMessage(L.T("preset.applied", number, ToolName(tool)), null);
    }

    // ---- timbri ----------------------------------------------------------------------------

    private void ShowStampPicker()
    {
        _surface.CommitText();
        var recent = _app.Settings.RecentStamps.Select(StampRef.Decode).OfType<StampRef>().ToList();
        ShowPopup(new StampPicker(_surface.Scaling, recent, _app.Settings.StampsFolder, _app.Settings.StampScale,
            stamp =>
            {
                _popup?.Hide();
                PickStamp(stamp);
            },
            scale =>
            {
                _app.Settings.StampScale = scale;
                _surface.StampScale = scale / 100f;
            },
            () =>
            {
                _popup?.Hide();
                _ = BrowseStampsAsync();
            }), ToolKind.Stamp);
    }

    private void PickStamp(StampRef stamp)
    {
        var recent = _app.Settings.RecentStamps;
        recent.Remove(stamp.Encode());
        recent.Insert(0, stamp.Encode());
        if (recent.Count > 12) recent.RemoveRange(12, recent.Count - 12);
        _surface.CurrentStamp = stamp;
        _surface.Tool = ToolKind.Stamp;
        ShowMessage(L.T("stamp.hint"), null);
    }

    /// <summary>Copia le immagini scelte nella cartella dei timbri personali e riapre il selettore.</summary>
    private async Task BrowseStampsAsync()
    {
        string[] files = await Dialogs.OpenImagesAsync(this, true);
        if (files.Length == 0) return;
        string folder = StampGrid.EnsureFolder(_app.Settings.StampsFolder);
        foreach (string file in files)
        {
            try
            {
                if (Path.GetDirectoryName(Path.GetFullPath(file)) == Path.GetFullPath(folder)) continue;
                File.Copy(file, FileNameTemplate.NextFreePath(Path.Combine(folder, Path.GetFileName(file))));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Error("Timbro non copiato: " + file, ex);
            }
        }
        ShowStampPicker();
    }

    /// <summary>
    /// Testo (OCR): evidenzia nell'immagine tutte le parole riconosciute, da selezionare e copiare direttamente lì.
    /// Chiamarla di nuovo esce dalla modalità.
    /// </summary>
    private async Task RecognizeTextAsync()
    {
        if (_surface.HasText)
        {
            _surface.HideText();
            ShowMessage("", null);
            return;
        }
        if (_ocrRunning) return;
        _ocrRunning = true;
        ShowMessage(L.T("ocr.working"), null);
        try
        {
            // Si legge anche dalle immagini inserite; il bianco sta sotto le zone trasparenti della tela allargata
            using var copy = ImageWriter.Flatten(_surface.Composite(), Color.White);
            var lines = await TextRecognizer.RecognizeLinesAsync(copy, _app.Settings);
            if (_closed) return;
            var layer = new TextLayer(lines);
            if (layer.Count == 0)
            {
                ShowMessage(L.T("ocr.nothing"), null);
                return;
            }
            _surface.ShowText(layer);
            _surface.Focus();
            ShowMessage(L.T("ocr.found", layer.Count), null);
        }
        catch (Exception ex)
        {
            if (ex is not OcrUnavailableException) Log.Error("OCR fallito", ex);
            if (!_closed) ShowMessage(ex.Message, null);
        }
        finally
        {
            _ocrRunning = false;
        }
    }

    /// <summary>Copia negli appunti il testo selezionato, o tutto il testo riconosciuto se non c'è una selezione.</summary>
    private async Task CopyRecognizedTextAsync()
    {
        string text = _surface.TextToCopy;
        if (text.Length == 0) return;
        await Output.Clipboard.SetTextAsync(text);
        ShowMessage(L.T("ocr.copied"), null);
    }

    private void ShowContextMenu()
    {
        var menu = new MenuFlyout();
        void Add(string key, Action action, string shortcut, bool enabled = true) => menu.Items.Add(Ui.Item(L.T(key), action, shortcut, enabled));
        if (_surface.HasText)
        {
            Add("ocr.copy", () => _ = CopyRecognizedTextAsync(), "Ctrl+C");
            Add("ocr.selectAll", _surface.SelectAllText, "Ctrl+A");
            Add("ocr.close", _surface.HideText, "Esc");
            menu.ShowAt(_surface, true);
            return;
        }
        bool any = _surface.Selection.Count > 0;
        Add("menu.toFront", () => _surface.Reorder(int.MaxValue), "Home", any);
        Add("menu.forward", () => _surface.Reorder(1), L.T("key.pageUp"), any);
        Add("menu.backward", () => _surface.Reorder(-1), L.T("key.pageDown"), any);
        Add("menu.toBack", () => _surface.Reorder(int.MinValue), L.T("key.end"), any);
        menu.Items.Add(new Avalonia.Controls.Separator());
        Add("menu.duplicate", _surface.Duplicate, "Ctrl+D", any);
        Add("menu.copy", _surface.CopySelection, "Ctrl+C", any);
        Add("menu.cut", _surface.CutSelection, "Ctrl+X", any);
        Add("menu.paste", () => _ = _surface.PasteAsync(), "Ctrl+V");
        Add("menu.delete", _surface.DeleteSelection, L.T("key.delete"), any);
        if (_surface.Selection.Count == 1 && Style.HasPresets(_surface.Selection[0].Kind))
        {
            var item = _surface.Selection[0];
            menu.Items.Add(new Avalonia.Controls.Separator());
            Add("menu.savePreset", () =>
            {
                var presets = PresetsFor(item.Kind);
                presets.Add(item.Style.Clone());
                SavePresets(item.Kind, presets);
                ShowMessage(L.T("preset.saved", presets.Count), null);
            }, "");
        }
        if (_surface.Selection.Any(item => item is BraceDrawable)) Add("menu.flipBrace", _surface.FlipBraces, "");
        menu.ShowAt(_surface, true);
    }

    // ---- tastiera --------------------------------------------------------------------------

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (_surface.IsEditingText) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if ((e.KeyModifiers & (KeyModifiers.Alt | KeyModifiers.Meta)) != 0) return;
        if (ctrl && GlobalKey(e.Key, shift, e.KeySymbol)) e.Handled = true;
        // Il resto vale solo quando il fuoco è sulla superficie, non mentre si scrive in una casella
        else if (_surface.IsFocused && SurfaceKey(e.Key, shift, ctrl)) e.Handled = true;
    }

    /// <summary>I comandi con Ctrl che valgono sempre.</summary>
    private bool GlobalKey(Key key, bool shift, string? symbol)
    {
        switch (key)
        {
            case Key.Enter: _ = shift ? SaveThenCloseAsync() : SaveThenCloseAsync(copy: true); return true;
            case Key.S: _ = SaveAsync(shift); return true;
            case Key.C when shift: _ = CopyImageAsync(); return true;
            case Key.T when !shift: _ = RecognizeTextAsync(); return true;
            case Key.B when !shift: _ = AddBorderAsync(); return true;
            case Key.OemPeriod: _surface.RotateImage(true); return true;
            case Key.OemComma: _surface.RotateImage(false); return true;
            case Key.D0 or Key.NumPad0: _surface.Zoom = 1f; return true;
            case Key.D9 or Key.NumPad9: ZoomToFit(); return true;
            case Key.OemPlus or Key.Add: ZoomStep(1); return true;
            case Key.OemMinus or Key.Subtract: ZoomStep(-1); return true;
        }
        // Dove + e - stanno su altri tasti
        if (symbol is "+" or "-")
        {
            ZoomStep(symbol == "+" ? 1 : -1);
            return true;
        }
        return false;
    }

    private bool SurfaceKey(Key key, bool shift, bool ctrl)
    {
        if (_surface.HasText)
        {
            switch (key)
            {
                case Key.C when ctrl: _ = CopyRecognizedTextAsync(); return true;
                case Key.A when ctrl: _surface.SelectAllText(); return true;
                case Key.Escape: _surface.HideText(); ShowMessage("", null); return true;
            }
        }

        float step = shift ? 10 : 1;
        if (ctrl)
        {
            switch (key)
            {
                case Key.Z: if (shift) _surface.Redo(); else _surface.Undo(); return true;
                case Key.Y: _surface.Redo(); return true;
                case Key.C: _surface.CopySelection(); return true;
                case Key.X: _surface.CutSelection(); return true;
                case Key.V: _ = _surface.PasteAsync(); return true;
                case Key.D: _surface.Duplicate(); return true;
                case Key.A: _surface.SelectAll(); return true;
                case Key.Left: _surface.NudgeSize(-step, 0); return true;
                case Key.Right: _surface.NudgeSize(step, 0); return true;
                case Key.Up: _surface.NudgeSize(0, -step); return true;
                case Key.Down: _surface.NudgeSize(0, step); return true;
                default: return false;
            }
        }
        switch (key)
        {
            case Key.Delete: _surface.DeleteSelection(); return true;
            case Key.Tab:
                if (_surface.Tool == ToolKind.CutOut) _surface.ToggleCutDirection();
                else _surface.SelectNext();
                return true;
            case Key.Home: _surface.Reorder(int.MaxValue); return true;
            case Key.End: _surface.Reorder(int.MinValue); return true;
            case Key.PageUp: _surface.Reorder(1); return true;
            case Key.PageDown: _surface.Reorder(-1); return true;
            case Key.Left: _surface.Nudge(-step, 0); return true;
            case Key.Right: _surface.Nudge(step, 0); return true;
            case Key.Up: _surface.Nudge(0, -step); return true;
            case Key.Down: _surface.Nudge(0, step); return true;
            case Key.Enter:
                if (_surface.EndPolyline()) return true;
                if (_surface.Tool is ToolKind.Crop or ToolKind.CutOut) ApplyImageTool();
                else _surface.CreateDefault();
                return true;
            case Key.Escape:
                if (_surface.EndPolyline()) return true;
                if (_surface.Tool is ToolKind.Crop or ToolKind.CutOut) CancelImageTool();
                else if (_surface.Tool != ToolKind.Select) _surface.Tool = ToolKind.Select;
                else _surface.SelectItems([]);
                return true;
        }
        if (shift) return false;
        switch (key)
        {
            case Key.C: _surface.Tool = ToolKind.Crop; return true;
            case Key.X: _surface.Tool = ToolKind.CutOut; return true;
            case Key.Z: _ = ResizeImageAsync(); return true;
            // 1–9: stile rapido dello strumento (o degli oggetti selezionati)
            case >= Key.D1 and <= Key.D9: ApplyPresetNumber(key - Key.D0); return true;
            case >= Key.NumPad1 and <= Key.NumPad9: ApplyPresetNumber(key - Key.NumPad0); return true;
        }
        foreach (var (tool, shortcut) in Tools)
        {
            if (shortcut != key) continue;
            if (tool == ToolKind.Stamp) ShowStampPicker();
            else _surface.Tool = tool;
            return true;
        }
        return false;
    }

    /// <summary>✓ / Invio di Ritaglia e Ritaglia inverso.</summary>
    private void ApplyImageTool()
    {
        if (_surface.Tool == ToolKind.CutOut) _surface.ApplyCutOut();
        else _surface.ApplyCrop();
    }

    /// <summary>✗ / Esc di Ritaglia e Ritaglia inverso.</summary>
    private void CancelImageTool()
    {
        if (_surface.Tool == ToolKind.CutOut) _surface.CancelCutOut();
        else _surface.CancelCrop();
    }

    // ---- chiusura --------------------------------------------------------------------------

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        _surface.CommitText();
        if (_surface.Modified && !_discardChanges)
        {
            if (e.CloseReason is not (WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown))
            {
                // Le modifiche si salvano sempre, senza chiedere: la finestra si chiude quando il salvataggio è finito
                e.Cancel = true;
                if (!_closing) _ = SaveThenCloseAsync();
                return;
            }
            SaveNow();
        }
        _autoSave.Stop();
        RememberToolStyles();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        base.OnClosed(e);
        _surface.Dispose();
    }

    /// <summary>
    /// Salva e chiude l'editor; falso se resta aperto. Se il salvataggio non riesce chiede se chiudere senza salvare.
    /// </summary>
    /// <param name="copy">Copia l'immagine negli appunti dopo il salvataggio, che con "copia il percorso" li sovrascriverebbe.</param>
    public async Task<bool> SaveThenCloseAsync(bool copy = false)
    {
        if (_closing) return false;
        _closing = true;
        _autoSave.Stop();
        try
        {
            while (_saving) await Task.Delay(50);
            if (_closed) return true;
            _surface.CommitText();
            bool failed = _surface.Modified && !await SaveAsync(false);
            if (_closed) return true;
            // Senza copia la finestra resta aperta: chiudendo si perderebbe ciò che si voleva incollare
            if (copy && !await CopyImageAsync()) return false;
            if (_closed) return true;
            if (failed)
            {
                if (!await Dialogs.ConfirmAsync(this, L.T("editor.closeUnsaved", _title))) return false;
                _discardChanges = true;
            }
        }
        finally
        {
            _closing = false;
        }
        if (!_closed) Close();
        return _closed;
    }
}
