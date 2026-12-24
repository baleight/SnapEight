using System.Diagnostics;
using SnapEight.App;
using SnapEight.Capture;
using SnapEight.Localization;
using SnapEight.Ocr;
using SnapEight.Output;

namespace SnapEight.Editor;

/// <summary>La finestra dell'editor: barra dei comandi, barra degli strumenti, barra delle proprietà, superficie e barra di stato.</summary>
internal sealed class EditorForm : Form
{
    private static readonly int[] ZoomLevels = [25, 50, 66, 75, 100, 200, 300, 400, 600];
    private static readonly (ToolKind Tool, Keys Key)[] Tools =
    [
        (ToolKind.Select, Keys.Escape), (ToolKind.Rect, Keys.R), (ToolKind.Ellipse, Keys.E), (ToolKind.Line, Keys.L),
        (ToolKind.Arrow, Keys.A), (ToolKind.Polyline, Keys.P), (ToolKind.Freehand, Keys.F), (ToolKind.Text, Keys.T), (ToolKind.Bubble, Keys.S),
        (ToolKind.Step, Keys.I), (ToolKind.Highlight, Keys.H), (ToolKind.Obfuscate, Keys.O), (ToolKind.Magnifier, Keys.G),
        (ToolKind.Brace, Keys.B), (ToolKind.Stamp, Keys.M),
    ];

    private readonly AppController _app;
    private readonly Surface _surface;
    private readonly Panel _scroll = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Current.Canvas };
    private readonly ToolStrip _top = new() { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top };
    private readonly ToolStrip _props = new() { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top };
    private readonly ToolStrip _toolBar = new() { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Left, LayoutStyle = ToolStripLayoutStyle.VerticalStackWithOverflow };
    private readonly StatusStrip _status = new();
    private readonly Dictionary<ToolKind, ToolStripButton> _toolButtons = [];
    private readonly Color _ink = Theme.Current.Text;
    private readonly int _iconSize, _toolIconSize;

    private ToolStripButton _undo = null!, _redo = null!, _cropAccept = null!, _cropCancel = null!, _shadow = null!, _bold = null!, _italic = null!;
    private ToolStripButton _lineColor = null!, _accentColor = null!, _presets = null!;
    private ToolStripLabel _toolName = null!;
    private ToolStripSplitButton _fillColor = null!;
    private ToolStripLabel _thicknessLabel = null!, _fontSizeLabel = null!, _sizeLabel = null!, _stepLabel = null!, _cornerLabel = null!, _magnifyLabel = null!;
    private NumericUpDown _thickness = null!, _fontSize = null!, _obfuscateSize = null!, _stepStart = null!, _corner = null!, _magnify = null!;
    private ToolStripControlHost _thicknessHost = null!, _fontSizeHost = null!, _obfuscateSizeHost = null!, _stepHost = null!, _cornerHost = null!, _magnifyHost = null!;
    private ToolStripComboBox _fontName = null!, _align = null!, _arrows = null!, _arrowShape = null!, _obfuscateMode = null!, _zoom = null!,
        _effect = null!, _bubbleShape = null!, _stepShape = null!, _stepFormat = null!;
    private ToolStripStatusLabel _sizeStatus = null!, _message = null!;
    private bool _ocrRunning;
    private string _title;
    private string? _filePath;
    // Salvataggio automatico: parte poco dopo l'ultima modifica (il pulsante Salva non c'è più)
    private readonly System.Windows.Forms.Timer _autoSave = new() { Interval = 1500 };
    private bool _saving;
    private bool _closing;
    private bool _discardChanges;
    private string? _savedPath;
    private bool _updating;
    private bool _rightClick;
    private string _stepIconLabel = "";

    /// <param name="items">Gli oggetti letti da un PNG modificabile (<see cref="EditorProject"/>), di cui l'editor diventa proprietario.</param>
    public EditorForm(AppController app, Bitmap image, string title, string? filePath, IReadOnlyList<Drawable>? items = null, int stepStart = 1)
    {
        _app = app;
        _title = string.IsNullOrWhiteSpace(title) ? L.T("editor.untitled") : title;
        _filePath = filePath;
        _iconSize = 20 * DeviceDpi / 96;
        _toolIconSize = 20 * DeviceDpi / 96;

        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont;
        Icon = app.Tray.AppIcon;
        KeyPreview = true;
        AllowDrop = true;
        MinimumSize = new Size(880, 600);
        StartPosition = FormStartPosition.Manual;

        Theme.StyleWindow(this);
        // Su un monitor con un'altra scala la finestra resta com'è: icone e immagine sono in pixel
        WindowDpi.KeepSizeOnDpiChange(this);
        _surface = new Surface(image);
        if (items is not null) _surface.LoadItems(items, stepStart);
        foreach (var (tool, values) in app.Settings.ToolDefaults)
        {
            if (Enum.TryParse(tool, out ToolKind kind)) _surface.ToolStyles[kind] = Style.FromDictionary(kind, values);
        }
        _surface.StateChanged += (_, _) => UpdateUi();
        _surface.StateChanged += (_, _) => ScheduleAutoSave();
        _autoSave.Tick += (_, _) => AutoSaveTick();
        _surface.SizeChanged += (_, _) => LayoutSurface();
        _surface.MouseWheel += OnSurfaceWheel;
        _surface.ContextRequested += (_, location) => ShowContextMenu(location);
        _surface.StampRequested += (_, _) => ShowStampPicker();
        _surface.CanvasGrown += (_, offset) => OnCanvasGrown(offset);
        _surface.StampScale = app.Settings.StampScale / 100f;
        _surface.CurrentStamp = app.Settings.RecentStamps.Select(StampRef.Decode).OfType<StampRef>().FirstOrDefault() is { Id.Length: > 0 } last ? last : null;
        _scroll.Controls.Add(_surface);
        _scroll.Resize += (_, _) => LayoutSurface();
        _scroll.MouseDown += (_, _) => _surface.Focus();

        BuildTopBar();
        BuildPropertyBar();
        BuildToolBar();
        BuildStatusBar();
        Controls.Add(_scroll);
        Controls.Add(_toolBar);
        Controls.Add(_props);
        Controls.Add(_top);
        Controls.Add(_status);

        FitWindowToImage();
        UpdateUi();
    }

    // ---- costruzione delle barre -----------------------------------------------------------

    private ToolStripButton AddButton(ToolStrip strip, string key, Image icon, Action action, string shortcut = "", bool showText = true)
    {
        string text = L.T(key);
        var button = new ToolStripButton(text, icon)
        {
            DisplayStyle = showText ? ToolStripItemDisplayStyle.ImageAndText : ToolStripItemDisplayStyle.Image,
            TextImageRelation = TextImageRelation.ImageAboveText,
            ToolTipText = shortcut.Length > 0 ? $"{text} ({shortcut})" : text,
            AutoToolTip = false,
        };
        button.Click += (_, _) => action();
        strip.Items.Add(button);
        return button;
    }

    private void BuildTopBar()
    {
        int U(int value) => value * DeviceDpi / 96;
        var p = Theme.Current;
        Bitmap Icon(string symbol, Color? color = null) => Icons.Symbol(symbol, _iconSize, color ?? _ink);
        // Barra dei comandi di Windows 11: 48 px, pulsanti alti 32, niente linea sotto
        _top.ImageScalingSize = new Size(_iconSize, _iconSize);
        _top.AutoSize = false;
        _top.Height = U(48);
        _top.Padding = new Padding(U(10), 0, U(10), 0);

        // A sinistra: cronologia, strumenti sull'immagine, inserimenti
        _undo = AddButton(_top, "editor.undo", Icon(Symbols.Undo), _surface.Undo, "Ctrl+Z");
        _redo = AddButton(_top, "editor.redo", Icon(Symbols.Redo), _surface.Redo, "Ctrl+Y");
        _top.Items.Add(new ToolStripSeparator());
        var crop = AddButton(_top, "editor.crop", Icon(Symbols.Crop), () => _surface.Tool = ToolKind.Crop, "C");
        _toolButtons[ToolKind.Crop] = crop;
        var cutOut = AddButton(_top, "editor.cutOut", Icon(Symbols.Cut), () => _surface.Tool = ToolKind.CutOut, "X");
        _toolButtons[ToolKind.CutOut] = cutOut;
        cutOut.ToolTipText = L.T("editor.cutOutTip");
        _cropAccept = AddButton(_top, "editor.cropApply", Icon(Symbols.Check, p.Accent), ApplyImageTool, "Invio");
        _cropCancel = AddButton(_top, "editor.cropCancel", Icon(Symbols.Close, p.Danger), CancelImageTool, "Esc");
        AddButton(_top, "editor.resize", Icon(Symbols.Resize), ResizeImage, "Z");
        AddButton(_top, "editor.rotateLeft", Icon(Symbols.RotateLeft), () => _surface.RotateImage(false), "Ctrl+,");
        AddButton(_top, "editor.rotateRight", Icon(Symbols.RotateRight), () => _surface.RotateImage(true), "Ctrl+.");
        AddButton(_top, "editor.border", Icon(Symbols.Border), AddBorder, "Ctrl+B");
        _top.Items.Add(new ToolStripSeparator());
        var insert = AddButton(_top, "editor.insertImage", Icon(Symbols.Image), InsertImage);
        var ocr = AddButton(_top, "editor.ocr", Icon(Symbols.TextScan), () => _ = RecognizeTextAsync(), "Ctrl+T");

        // A destra (il primo aggiunto è il più esterno): l'azione principale piena d'accento, poi i salvataggi
        var copyExit = AddButton(_top, "editor.copyExit", Icon(Symbols.Check, p.AccentText), CopyAndExit, "Ctrl+Invio");
        copyExit.Tag = ThemedRenderer.Primary;
        copyExit.DisplayStyle = ToolStripItemDisplayStyle.Text;
        var saveAs = AddButton(_top, "editor.saveAs", Icon(Symbols.SaveAs), () => _ = SaveAsync(true), "Ctrl+Shift+S");
        saveAs.Tag = ThemedRenderer.Standard;
        saveAs.DisplayStyle = ToolStripItemDisplayStyle.Text;
        var saveExit = AddButton(_top, "editor.saveExit", Icon(Symbols.Save), () => _ = SaveThenCloseAsync(), "Ctrl+Shift+Invio");
        var copy = AddButton(_top, "editor.copy", Icon(Symbols.Copy), CopyImage, "Ctrl+Shift+C");
        ToolStripButton[] right = [copyExit, saveAs, saveExit, copy], withText = [insert, ocr, copyExit, saveAs];

        foreach (var button in _top.Items.OfType<ToolStripButton>())
        {
            bool text = withText.Contains(button);
            button.Margin = new Padding(U(2), U(8), U(2), U(8));
            button.TextImageRelation = TextImageRelation.ImageBeforeText;
            if (right.Contains(button)) button.Alignment = ToolStripItemAlignment.Right;
            if (!text) button.DisplayStyle = ToolStripItemDisplayStyle.Image;
            button.Padding = text ? new Padding(U(8), 0, U(10), 0) : new Padding(U(5), 0, U(5), 0);
        }
        copyExit.Padding = saveAs.Padding = new Padding(U(12), 0, U(12), 0);
    }

    private void BuildToolBar()
    {
        // Colonna degli strumenti: 48 px sullo strato del contenuto, pulsanti di 34 px (quindici strumenti in 600 px di finestra)
        int side = 34 * DeviceDpi / 96, gap = 7 * DeviceDpi / 96;
        _toolBar.ImageScalingSize = new Size(_toolIconSize, _toolIconSize);
        _toolBar.Tag = ThemedRenderer.OnLayer;
        _toolBar.AutoSize = false;
        _toolBar.Width = side + gap * 2;
        _toolBar.Padding = new Padding(0, gap, 0, 0);
        foreach (var (tool, key) in Tools)
        {
            var kind = tool;
            var button = AddButton(_toolBar, "tool." + tool, ToolIcon(tool), () => OnToolClick(kind),
                key == Keys.Escape ? "Esc" : key.ToString(), showText: false);
            button.AutoSize = false;
            button.Size = new Size(side, side);
            button.Margin = new Padding(gap, 0, gap - 1, 1);
            if (Style.HasPresets(tool)) button.ToolTipText += Environment.NewLine + L.T("preset.tip");
            // ToolStripButton non genera Click col tasto destro: il pannello degli stili si apre qui
            button.MouseDown += (_, e) => _rightClick = e.Button == MouseButtons.Right;
            button.MouseUp += (_, e) =>
            {
                if (e.Button == MouseButtons.Right && _rightClick) OnToolClick(kind);
            };
            _toolButtons[tool] = button;
        }
    }

    private Bitmap ToolIcon(ToolKind tool, string stepLabel = "1")
    {
        var icon = Icons.Tool(tool, _toolIconSize, _ink, stepLabel);
        return Style.HasPresets(tool) ? Icons.MarkCorner(icon, _ink) : icon;
    }

    /// <summary>Il nome di uno strumento senza le istruzioni tra parentesi del suggerimento.</summary>
    private static string ToolName(ToolKind tool)
    {
        string name = L.T(tool switch { ToolKind.Crop => "editor.crop", ToolKind.CutOut => "editor.cutOut", ToolKind.Image => "editor.insertImage", _ => "tool." + tool });
        int extra = name.IndexOf(" (", StringComparison.Ordinal);
        return extra > 0 ? name[..extra] : name;
    }

    /// <summary>Clic su uno strumento: lo sceglie; se è già attivo o col tasto destro apre gli stili rapidi. Il timbro apre il selettore.</summary>
    private void OnToolClick(ToolKind tool)
    {
        bool right = _rightClick;
        _rightClick = false;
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
    }

    private NumericUpDown AddNumber(string labelKey, int min, int max, Action<int> changed, out ToolStripLabel label, out ToolStripControlHost host)
    {
        label = new ToolStripLabel(L.T(labelKey)) { Tag = ThemedRenderer.Muted };
        var box = new NumericUpDown { Minimum = min, Maximum = max, Width = 52 * DeviceDpi / 96 };
        box.ValueChanged += (_, _) =>
        {
            if (!_updating) changed((int)box.Value);
        };
        host = new ToolStripControlHost(box);
        _props.Items.Add(label);
        _props.Items.Add(host);
        return box;
    }

    private ToolStripComboBox AddCombo(IEnumerable<string> items, int width, Action<int> changed)
    {
        var combo = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = width * DeviceDpi / 96 };
        combo.Items.AddRange([.. items]);
        combo.SelectedIndexChanged += (_, _) =>
        {
            if (!_updating && combo.SelectedIndex >= 0) changed(combo.SelectedIndex);
            _surface.Focus();
        };
        _props.Items.Add(combo);
        return combo;
    }

    private void BuildPropertyBar()
    {
        // Barra delle proprietà: 44 px sullo strato del contenuto, col nome dello strumento in evidenza a sinistra
        int size = 20 * DeviceDpi / 96;
        _props.ImageScalingSize = new Size(size, size);
        _props.Tag = ThemedRenderer.OnLayer;
        _props.AutoSize = false;
        _props.Height = 44 * DeviceDpi / 96;
        _props.Padding = new Padding(14 * DeviceDpi / 96, 0, 12 * DeviceDpi / 96, 0);
        _toolName = new ToolStripLabel
        {
            Font = new Font(Font, FontStyle.Bold),
            AutoSize = false,
            Width = 110 * DeviceDpi / 96,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _props.Items.Add(_toolName);

        _lineColor = new ToolStripButton(L.T("prop.line")) { DisplayStyle = ToolStripItemDisplayStyle.ImageAndText };
        _lineColor.Click += (_, _) => PickColor(CurrentStyle().Line, false, c => _surface.ChangeStyle("line", s => s.Line = c));
        _props.Items.Add(_lineColor);

        _fillColor = new ToolStripSplitButton(L.T("prop.fill")) { DisplayStyle = ToolStripItemDisplayStyle.ImageAndText };
        _fillColor.ButtonClick += (_, _) => PickColor(CurrentStyle().Fill, true, c => _surface.ChangeStyle("fill", s => s.Fill = c));
        _fillColor.DropDownItems.Add(L.T("prop.noFill"), null, (_, _) => _surface.ChangeStyle("fill", s => s.Fill = Color.Transparent));
        _props.Items.Add(_fillColor);

        _thickness = AddNumber("prop.thickness", 0, 50, v => _surface.ChangeStyle("thickness", s => s.Thickness = v), out _thicknessLabel, out _thicknessHost);
        _shadow = new ToolStripButton(L.T("prop.shadow")) { CheckOnClick = true };
        _shadow.Click += (_, _) => { bool on = _shadow.Checked; _surface.ChangeStyle("shadow", s => s.Shadow = on); };
        _props.Items.Add(_shadow);

        _fontName = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 150 * DeviceDpi / 96 };
        _fontName.DropDown += (_, _) =>
        {
            // L'elenco dei font si legge solo quando l'utente apre la tendina
            if (_fontName.Items.Count > 1) return;
            string current = _fontName.Text;
            _updating = true;
            _fontName.Items.Clear();
            _fontName.Items.AddRange([.. FontFamily.Families.Where(f => f.IsStyleAvailable(FontStyle.Regular)).Select(f => f.Name)]);
            _fontName.SelectedItem = current;
            _updating = false;
        };
        _fontName.SelectedIndexChanged += (_, _) =>
        {
            if (_updating || _fontName.SelectedItem is not string name) return;
            _surface.ChangeStyle("font", s => s.FontName = name);
            _surface.Focus();
        };
        _props.Items.Add(_fontName);
        _fontSize = AddNumber("prop.fontSize", 4, 200, v => _surface.ChangeStyle("fontSize", s => s.FontSize = v), out _fontSizeLabel, out _fontSizeHost);
        _fontSizeLabel.Visible = false;
        _bold = new ToolStripButton("G") { CheckOnClick = true, Font = new Font(Font, FontStyle.Bold), ToolTipText = L.T("prop.bold") };
        _bold.Click += (_, _) => { bool on = _bold.Checked; _surface.ChangeStyle("bold", s => s.Bold = on); };
        _italic = new ToolStripButton("C") { CheckOnClick = true, Font = new Font(Font, FontStyle.Italic), ToolTipText = L.T("prop.italic") };
        _italic.Click += (_, _) => { bool on = _italic.Checked; _surface.ChangeStyle("italic", s => s.Italic = on); };
        if (L.Language != "it") { _bold.Text = "B"; _italic.Text = "I"; }
        _props.Items.Add(_bold);
        _props.Items.Add(_italic);
        _align = AddCombo([L.T("prop.alignLeft"), L.T("prop.alignCenter"), L.T("prop.alignRight")], 86,
            i => _surface.ChangeStyle("align", s => s.HAlign = (StringAlignment)i));

        _effect = AddCombo([L.T("prop.effectNone"), L.T("prop.effectOutline"), L.T("prop.effectShadow"), L.T("prop.effectGlow")], 100,
            i => _surface.ChangeStyle("effect", s => s.Effect = (TextEffect)i));
        _accentColor = new ToolStripButton(L.T("prop.accent")) { DisplayStyle = ToolStripItemDisplayStyle.ImageAndText };
        _accentColor.Click += (_, _) => PickColor(CurrentStyle().Accent, false, c => _surface.ChangeStyle("accent", s => s.Accent = c));
        _props.Items.Add(_accentColor);
        _corner = AddNumber("prop.corner", 0, 100, v => _surface.ChangeStyle("corner", s => s.CornerRadius = v), out _cornerLabel, out _cornerHost);

        _arrows = AddCombo([L.T("prop.arrowNone"), L.T("prop.arrowEnd"), L.T("prop.arrowStart"), L.T("prop.arrowBoth")], 110,
            i => _surface.ChangeStyle("arrows", s => s.Arrows = (ArrowHeads)i));
        _arrowShape = AddCombo([L.T("prop.arrowClassic"), L.T("prop.arrowTapered"), L.T("prop.arrowBlock")], 96,
            i => _surface.ChangeStyle("arrowShape", s => s.ArrowShape = (ArrowShape)i));
        _bubbleShape = AddCombo([L.T("prop.bubbleRounded"), L.T("prop.bubbleRect"), L.T("prop.bubbleEllipse"), L.T("prop.bubbleLabel")], 110,
            i => _surface.ChangeStyle("bubble", s => s.Bubble = (BubbleShape)i));
        _stepShape = AddCombo([L.T("prop.stepCircle"), L.T("prop.stepSquare"), L.T("prop.stepPin"), L.T("prop.stepPlain")], 96,
            i => _surface.ChangeStyle("stepShape", s => s.StepShape = (StepShape)i));
        _stepFormat = AddCombo([L.T("prop.stepNumbers"), L.T("prop.stepLetters")], 86,
            i => _surface.ChangeStyle("stepFormat", s => s.StepFormat = (StepFormat)i));
        _magnify = AddNumber("prop.magnify", 2, 8, v => _surface.ChangeStyle("magnify", s => s.Magnify = v), out _magnifyLabel, out _magnifyHost);

        _obfuscateMode = AddCombo([L.T("prop.pixelate"), L.T("prop.blur")], 96, i => _surface.ChangeStyle("mode", s => s.Mode = (ObfuscateMode)i));
        _obfuscateSize = AddNumber("prop.size", 2, 60, v => _surface.ChangeStyle("obfuscateSize", s =>
        {
            if (s.Mode == ObfuscateMode.Pixelate) s.PixelSize = v;
            else s.BlurRadius = v;
        }), out _sizeLabel, out _obfuscateSizeHost);

        _stepStart = AddNumber("prop.stepStart", 0, 999, v =>
        {
            _surface.StepStart = v;
            _surface.Invalidate();
            UpdateUi();
        }, out _stepLabel, out _stepHost);

        // A destra: gli stili rapidi dello strumento (lo stesso pannello del secondo clic sullo strumento)
        _presets = new ToolStripButton(L.T("preset.title")) { Alignment = ToolStripItemAlignment.Right, Tag = ThemedRenderer.Standard, AutoToolTip = false };
        _presets.Click += (_, _) =>
        {
            var tool = PresetTarget();
            if (Style.HasPresets(tool)) ShowPresetPanel(tool);
        };
        _props.Items.Add(_presets);

        int v = 8 * DeviceDpi / 96, h = 8 * DeviceDpi / 96;
        foreach (ToolStripItem item in _props.Items)
        {
            if (item is not (ToolStripButton or ToolStripSplitButton)) continue;
            item.Margin = new Padding(2, v, 2, v);
            if (item is ToolStripButton) item.Padding = new Padding(h / 2, 0, h / 2, 0);
        }
        _presets.Padding = new Padding(h, 0, h, 0);
    }

    private void BuildStatusBar()
    {
        _sizeStatus = new ToolStripStatusLabel();
        _message = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft, IsLink = false,
            LinkColor = Theme.Current.Accent, ActiveLinkColor = Theme.Current.Accent, VisitedLinkColor = Theme.Current.Accent };
        _message.Click += (_, _) =>
        {
            if (_savedPath is null) return;
            var menu = new ContextMenuStrip();
            menu.Items.Add(L.T("editor.copyPath"), null, (_, _) => Clipboard.SetText(_savedPath));
            menu.Items.Add(L.T("editor.openFolder"), null, (_, _) => Destinations.ShowInExplorer(_savedPath));
            menu.Show(Cursor.Position);
        };
        _zoom = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 90 * DeviceDpi / 96 };
        _zoom.Items.AddRange([.. ZoomLevels.Select(z => (object)$"{z}%"), L.T("editor.zoomFit")]);
        _zoom.SelectedIndexChanged += (_, _) =>
        {
            if (_updating) return;
            if (_zoom.SelectedIndex == ZoomLevels.Length) ZoomToFit();
            else if (_zoom.SelectedIndex >= 0) _surface.Zoom = ZoomLevels[_zoom.SelectedIndex] / 100f;
            _surface.Focus();
        };
        _status.AutoSize = false;
        _status.Height = 28 * DeviceDpi / 96;
        _status.Items.AddRange([_sizeStatus, _message, new ToolStripStatusLabel("Zoom"), _zoom]);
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
        // il suggerimento dei timbri vale solo finché lo strumento è attivo
        if (_surface.Tool != ToolKind.Stamp && _message.Text == L.T("stamp.hint")) ShowMessage("", null);
        _updating = true;
        try
        {
            // Proprietà in comune tra gli oggetti selezionati; senza selezione, quelle dello strumento
            var uses = _surface.Selection.Count > 0
                ? _surface.Selection.Select(item => item.Uses).Aggregate((a, b) => a & b)
                : UsesOf(_surface.Tool);
            var style = CurrentStyle();
            bool stepRelevant = _surface.Tool == ToolKind.Step || _surface.Selection.Any(item => item is StepDrawable);

            _lineColor.Visible = uses.HasFlag(StyleProps.Line);
            _fillColor.Visible = uses.HasFlag(StyleProps.Fill);
            _thicknessLabel.Visible = _thicknessHost.Visible = uses.HasFlag(StyleProps.Thickness);
            _shadow.Visible = uses.HasFlag(StyleProps.Shadow);
            _fontName.Visible = _fontSizeHost.Visible = _bold.Visible = _italic.Visible = _align.Visible = uses.HasFlag(StyleProps.Font);
            _arrows.Visible = uses.HasFlag(StyleProps.Arrow);
            _arrowShape.Visible = uses.HasFlag(StyleProps.ArrowShape);
            _cornerLabel.Visible = _cornerHost.Visible = uses.HasFlag(StyleProps.Corner);
            _effect.Visible = uses.HasFlag(StyleProps.TextEffect);
            _accentColor.Visible = uses.HasFlag(StyleProps.TextEffect) && style.Effect != TextEffect.None;
            _bubbleShape.Visible = uses.HasFlag(StyleProps.BubbleShape);
            _stepShape.Visible = _stepFormat.Visible = uses.HasFlag(StyleProps.StepShape);
            _magnifyLabel.Visible = _magnifyHost.Visible = uses.HasFlag(StyleProps.Magnify);
            _obfuscateMode.Visible = _sizeLabel.Visible = _obfuscateSizeHost.Visible = uses.HasFlag(StyleProps.Obfuscate);
            _stepLabel.Visible = _stepHost.Visible = stepRelevant;

            int swatch = _props.ImageScalingSize.Width;
            _lineColor.Image?.Dispose();
            _lineColor.Image = Icons.ColorSwatch(swatch, style.Line, true);
            _fillColor.Image?.Dispose();
            _fillColor.Image = Icons.ColorSwatch(swatch, style.Fill, false);
            _accentColor.Image?.Dispose();
            _accentColor.Image = Icons.ColorSwatch(swatch, style.Accent, false);
            _corner.Value = Math.Clamp(style.CornerRadius, 0, 100);
            _effect.SelectedIndex = (int)style.Effect;
            _arrowShape.SelectedIndex = (int)style.ArrowShape;
            _bubbleShape.SelectedIndex = (int)style.Bubble;
            _stepShape.SelectedIndex = (int)style.StepShape;
            _stepFormat.SelectedIndex = (int)style.StepFormat;
            _magnify.Value = Math.Clamp(style.Magnify, 2, 8);
            _thickness.Value = Math.Clamp(style.Thickness, 0, 50);
            _shadow.Checked = style.Shadow;
            if (!_fontName.Items.Contains(style.FontName)) _fontName.Items.Add(style.FontName);
            _fontName.SelectedItem = style.FontName;
            _fontSize.Value = Math.Clamp((int)Math.Round(style.FontSize), 4, 200);
            _bold.Checked = style.Bold;
            _italic.Checked = style.Italic;
            _align.SelectedIndex = (int)style.HAlign;
            _arrows.SelectedIndex = (int)style.Arrows;
            _obfuscateMode.SelectedIndex = (int)style.Mode;
            _obfuscateSize.Value = Math.Clamp(style.Mode == ObfuscateMode.Pixelate ? style.PixelSize : style.BlurRadius, 2, 60);
            _stepStart.Value = Math.Clamp(_surface.StepStart, 0, 999);

            // Lo strumento attivo si riconosce dal fondo e dalla barretta d'accento: l'icona non cambia colore
            foreach (var (tool, button) in _toolButtons) button.Checked = tool == _surface.Tool;
            var shown = PresetTarget();
            _toolName.Text = ToolName(shown);
            _presets.Visible = Style.HasPresets(shown);
            _undo.Enabled = _surface.CanUndo;
            _redo.Enabled = _surface.CanRedo;
            _cropAccept.Visible = _cropCancel.Visible = _surface.Tool is ToolKind.Crop or ToolKind.CutOut;
            _cropAccept.Enabled = _surface.Tool == ToolKind.CutOut ? _surface.CanApplyCutOut : _surface.CropArea is not null;
            _cropCancel.ToolTipText = L.T(_surface.Tool == ToolKind.CutOut ? "editor.cutOutCancel" : "editor.cropCancel") + " (Esc)";

            string next = StepDrawable.Label(_surface.NextStepNumber, _surface.ToolStyles[ToolKind.Step].StepFormat);
            if (next != _stepIconLabel)
            {
                _stepIconLabel = next;
                _toolButtons[ToolKind.Step].Image?.Dispose();
                _toolButtons[ToolKind.Step].Image = ToolIcon(ToolKind.Step, next);
            }

            _sizeStatus.Text = $"{_surface.Image.Width} × {_surface.Image.Height} px";
            int percent = (int)Math.Round(_surface.Zoom * 100);
            int index = Array.IndexOf(ZoomLevels, percent);
            if (index >= 0) _zoom.SelectedIndex = index;
            else
            {
                _zoom.SelectedIndex = -1;
                _zoom.ToolTipText = percent + "%";
            }
            Text = $"{_title}{(_surface.Modified ? " *" : "")} – SnapEight";
        }
        finally
        {
            _updating = false;
        }
    }

    private void PickColor(Color current, bool fill, Action<Color> apply)
    {
        var recent = _app.Settings.RecentColors;
        using var dialog = new ColorDialog
        {
            Color = current.A == 0 ? Color.White : Color.FromArgb(255, current),
            FullOpen = true,
            CustomColors = [.. recent.Select(Style.TextToColor).OfType<Color>().Take(16).Select(ColorTranslator.ToOle)],
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string text = Style.ColorToText(dialog.Color);
        recent.Remove(text);
        recent.Insert(0, text);
        if (recent.Count > 16) recent.RemoveRange(16, recent.Count - 16);
        apply(dialog.Color);
        _surface.Focus();
    }

    // ---- layout e zoom ---------------------------------------------------------------------

    private void FitWindowToImage()
    {
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        PerformLayout();
        int chromeW = Width - _scroll.ClientSize.Width, chromeH = Height - _scroll.ClientSize.Height;
        int width = Math.Clamp(_surface.Image.Width + chromeW + 24, MinimumSize.Width, area.Width * 9 / 10);
        int height = Math.Clamp(_surface.Image.Height + chromeH + 24, MinimumSize.Height, area.Height * 9 / 10);
        if (!_app.Settings.EditorFitWindowToImage)
        {
            width = Math.Max(width, area.Width * 7 / 10);
            height = Math.Max(height, area.Height * 7 / 10);
        }
        Bounds = new Rectangle(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
    }

    /// <summary>
    /// La tela si è allargata: la finestra cresce (se deve seguire l'immagine e non è ingrandita)
    /// e lo scorrimento compensa lo spostamento del contenuto, così ciò che si guardava resta fermo.
    /// </summary>
    private void OnCanvasGrown(Point offset)
    {
        var position = _scroll.AutoScrollPosition;
        if (_app.Settings.EditorFitWindowToImage && WindowState == FormWindowState.Normal)
        {
            var area = Screen.FromControl(this).WorkingArea;
            int chromeW = Width - _scroll.ClientSize.Width, chromeH = Height - _scroll.ClientSize.Height;
            int width = Math.Max(Width, Math.Min(_surface.Width + chromeW + 24, area.Width * 9 / 10));
            int height = Math.Max(Height, Math.Min(_surface.Height + chromeH + 24, area.Height * 9 / 10));
            if (width != Width || height != Height)
            {
                int x = Math.Clamp(Left - (width - Width) / 2, area.Left, Math.Max(area.Left, area.Right - width));
                int y = Math.Clamp(Top - (height - Height) / 2, area.Top, Math.Max(area.Top, area.Bottom - height));
                Bounds = new Rectangle(x, y, width, height);
            }
        }
        LayoutSurface();
        _scroll.AutoScrollPosition = new Point(
            -position.X + (int)Math.Round(offset.X * _surface.Zoom),
            -position.Y + (int)Math.Round(offset.Y * _surface.Zoom));
    }

    private void LayoutSurface()
    {
        var client = _scroll.ClientSize;
        int x = Math.Max(0, (client.Width - _surface.Width) / 2), y = Math.Max(0, (client.Height - _surface.Height) / 2);
        _surface.Location = new Point(x + _scroll.AutoScrollPosition.X, y + _scroll.AutoScrollPosition.Y);
    }

    private void ZoomToFit()
    {
        var client = _scroll.ClientSize;
        _surface.Zoom = Math.Min((client.Width - 8f) / _surface.Image.Width, (client.Height - 8f) / _surface.Image.Height);
    }

    private void ZoomStep(int direction)
    {
        int percent = (int)Math.Round(_surface.Zoom * 100);
        int next = direction > 0
            ? ZoomLevels.FirstOrDefault(z => z > percent, ZoomLevels[^1])
            : ZoomLevels.LastOrDefault(z => z < percent, ZoomLevels[0]);
        _surface.Zoom = next / 100f;
    }

    private void OnSurfaceWheel(object? sender, MouseEventArgs e)
    {
        if ((ModifierKeys & Keys.Control) != 0)
        {
            ZoomStep(e.Delta);
            return;
        }
        var position = _scroll.AutoScrollPosition;
        bool horizontal = (ModifierKeys & Keys.Shift) != 0;
        _scroll.AutoScrollPosition = new Point(-position.X - (horizontal ? e.Delta : 0), -position.Y - (horizontal ? 0 : e.Delta));
    }

    // ---- comandi ---------------------------------------------------------------------------

    private void RememberToolStyles()
    {
        foreach (var (tool, style) in _surface.ToolStyles) _app.Settings.ToolDefaults[tool.ToString()] = style.ToDictionary();
        _app.Settings.Save();
    }

    private void CopyImage()
    {
        CopyRendered();
        ShowMessage(L.T("editor.copied"), null);
    }

    private void CopyRendered()
    {
        using var image = _surface.Render();
        Destinations.CopyImage(image, _app);
    }

    /// <summary>Salva le modifiche in sospeso (finiscono anche nel file e nello storico), copia e chiude.</summary>
    private void CopyAndExit() => _ = SaveThenCloseAsync(copy: true);

    private void ScheduleAutoSave()
    {
        if (!_surface.Modified || _closing) return;
        _autoSave.Stop();
        _autoSave.Start();
    }

    private void AutoSaveTick()
    {
        _autoSave.Stop();
        if (!_surface.Modified || _closing || IsDisposed) return;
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
        int version = _surface.ChangeCount;
        try
        {
            using var image = _surface.Render();
            // Gli oggetti vanno nel PNG: riaprendo il file restano modificabili
            byte[]? project = _surface.Items.Count > 0 ? EditorProject.Serialize(_surface.Image, _surface.Items, _surface.StepStart) : null;
            string? path;
            if (askName)
            {
                path = await Destinations.SaveAsAsync(image, _filePath ?? FileNameTemplate.Sanitize(_title), _app, null, project);
            }
            else if (_filePath is not null)
            {
                using var copy = new Bitmap(image);
                string target = EditablePath(_filePath);
                int quality = _app.Settings.JpegQuality;
                await Task.Run(() => ImageWriter.Save(copy, target, quality, project));
                path = target;
            }
            else
            {
                using var capture = new CaptureResult(new Bitmap(image), _title == L.T("editor.untitled") ? "" : _title, "", DateTime.Now);
                path = await Destinations.SaveToFolderAsync(capture, _app, project, png: true);
            }
            if (path is null || IsDisposed) return false;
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
            else MessageBox.Show(this, ex.Message, L.T("dest.failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        finally
        {
            _saving = false;
        }
    }

    /// <summary>Salvataggio sincrono, quando Windows o il programma si chiudono e non c'è tempo per attendere.</summary>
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
        _message.IsLink = savedPath is not null;
    }

    private void ResizeImage()
    {
        if (Dialogs.AskSize(this, _surface.Image.Size) is { } size && size != _surface.Image.Size) _surface.ResizeImage(size.Width, size.Height);
    }

    private void AddBorder()
    {
        if (Dialogs.AskBorder(this, Color.Black) is { } border) _surface.AddBorder(border.Thickness, border.Color);
    }

    private void InsertImage()
    {
        using var dialog = new OpenFileDialog { Filter = ImageWriter.OpenFilter, Multiselect = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        foreach (string file in dialog.FileNames)
        {
            try
            {
                _surface.AddImage(ImageWriter.Load(file), _surface.VisibleCenter());
            }
            catch (Exception ex)
            {
                Log.Error("Immagine da inserire non leggibile: " + file, ex);
                MessageBox.Show(this, ex.Message, L.T("dest.failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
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

    private void ShowPresetPanel(ToolKind tool)
    {
        _surface.CommitText();
        ToolStripDropDown? drop = null;
        var panel = new PresetPanel(tool, PresetsFor(tool),
            () => _surface.Selection.FirstOrDefault(item => item.Kind == tool)?.Style ?? _surface.ToolStyles[tool],
            preset => _surface.ApplyPreset(tool, preset),
            presets => SavePresets(tool, presets),
            DeviceDpi);
        panel.CloseRequested += (_, _) => drop?.Close();
        var button = _toolButtons[tool];
        drop = Popup.Show(this, panel, _toolBar.PointToScreen(new Point(button.Bounds.Right + 2, button.Bounds.Top)));
    }

    private void ApplyPresetNumber(int number)
    {
        var tool = PresetTarget();
        if (!Style.HasPresets(tool)) return;
        var presets = PresetsFor(tool);
        if (number > presets.Count) return;
        _surface.ApplyPreset(tool, presets[number - 1]);
        ShowMessage(L.T("preset.applied", number, L.T("tool." + tool)), null);
    }

    // ---- timbri ----------------------------------------------------------------------------

    private void ShowStampPicker()
    {
        _surface.CommitText();
        var recent = _app.Settings.RecentStamps.Select(StampRef.Decode).OfType<StampRef>().ToList();
        ToolStripDropDown? drop = null;
        var picker = new StampPicker(DeviceDpi, recent, _app.Settings.StampsFolder, _app.Settings.StampScale,
            stamp =>
            {
                drop?.Close();
                PickStamp(stamp);
            },
            scale =>
            {
                _app.Settings.StampScale = scale;
                _surface.StampScale = scale / 100f;
            },
            () =>
            {
                drop?.Close();
                BeginInvoke(BrowseStamps);
            });
        var button = _toolButtons[ToolKind.Stamp];
        drop = Popup.Show(this, picker, _toolBar.PointToScreen(new Point(button.Bounds.Right + 2, button.Bounds.Top)));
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
    private void BrowseStamps()
    {
        using var dialog = new OpenFileDialog { Filter = ImageWriter.OpenFilter, Multiselect = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string folder = StampGrid.EnsureFolder(_app.Settings.StampsFolder);
        foreach (string file in dialog.FileNames)
        {
            try
            {
                string target = Path.Combine(folder, Path.GetFileName(file));
                for (int n = 2; File.Exists(target) && !string.Equals(Path.GetFullPath(target), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase); n++)
                    target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(file)} ({n}){Path.GetExtension(file)}");
                if (!File.Exists(target)) File.Copy(file, target);
            }
            catch (Exception ex)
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
            using var opaque = ImageWriter.Flatten(_surface.Composite(), Color.White);
            using var copy = new Bitmap(opaque);
            var lines = await TextRecognizer.RecognizeLinesAsync(copy, _app.Settings);
            if (IsDisposed) return;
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
            if (!IsDisposed) ShowMessage(ex.Message, null);
        }
        finally
        {
            _ocrRunning = false;
        }
    }

    /// <summary>Copia negli appunti il testo selezionato, o tutto il testo riconosciuto se non c'è una selezione.</summary>
    private void CopyRecognizedText()
    {
        string text = _surface.TextToCopy;
        if (text.Length == 0) return;
        Clipboard.SetText(text);
        ShowMessage(L.T("ocr.copied"), null);
    }

    private void ShowContextMenu(Point location)
    {
        var menu = new ContextMenuStrip();
        if (_surface.HasText)
        {
            menu.Items.Add(new ToolStripMenuItem(L.T("ocr.copy"), null, (_, _) => CopyRecognizedText()) { ShortcutKeyDisplayString = "Ctrl+C" });
            menu.Items.Add(new ToolStripMenuItem(L.T("ocr.selectAll"), null, (_, _) => _surface.SelectAllText()) { ShortcutKeyDisplayString = "Ctrl+A" });
            menu.Items.Add(new ToolStripMenuItem(L.T("ocr.close"), null, (_, _) => _surface.HideText()) { ShortcutKeyDisplayString = "Esc" });
            menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
            menu.Show(_surface, location);
            return;
        }
        bool any = _surface.Selection.Count > 0;
        void Add(string key, Action action, string shortcut, bool enabled = true) =>
            menu.Items.Add(new ToolStripMenuItem(L.T(key), null, (_, _) => action()) { ShortcutKeyDisplayString = shortcut, Enabled = enabled });

        Add("menu.toFront", () => _surface.Reorder(int.MaxValue), "Home", any);
        Add("menu.forward", () => _surface.Reorder(1), L.T("key.pageUp"), any);
        Add("menu.backward", () => _surface.Reorder(-1), L.T("key.pageDown"), any);
        Add("menu.toBack", () => _surface.Reorder(int.MinValue), L.T("key.end"), any);
        menu.Items.Add(new ToolStripSeparator());
        Add("menu.duplicate", _surface.Duplicate, "Ctrl+D", any);
        Add("menu.copy", _surface.CopySelection, "Ctrl+C", any);
        Add("menu.cut", _surface.CutSelection, "Ctrl+X", any);
        Add("menu.paste", _surface.Paste, "Ctrl+V");
        Add("menu.delete", _surface.DeleteSelection, L.T("key.delete"), any);
        if (_surface.Selection.Count == 1 && Style.HasPresets(_surface.Selection[0].Kind))
        {
            var item = _surface.Selection[0];
            menu.Items.Add(new ToolStripSeparator());
            Add("menu.savePreset", () =>
            {
                var presets = PresetsFor(item.Kind);
                presets.Add(item.Style.Clone());
                SavePresets(item.Kind, presets);
                ShowMessage(L.T("preset.saved", presets.Count), null);
            }, "");
        }
        if (_surface.Selection.Any(item => item is BraceDrawable)) Add("menu.flipBrace", _surface.FlipBraces, "");
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(_surface, location);
    }

    // ---- tastiera --------------------------------------------------------------------------

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_surface.IsEditingText) return base.ProcessCmdKey(ref msg, keyData);

        // Comandi sempre validi
        switch (keyData)
        {
            case Keys.Control | Keys.Enter: CopyAndExit(); return true;
            case Keys.Control | Keys.Shift | Keys.Enter: _ = SaveThenCloseAsync(); return true;
            case Keys.Control | Keys.S: _ = SaveAsync(false); return true;
            case Keys.Control | Keys.Shift | Keys.S: _ = SaveAsync(true); return true;
            case Keys.Control | Keys.Shift | Keys.C: CopyImage(); return true;
            case Keys.Control | Keys.T: _ = RecognizeTextAsync(); return true;
            case Keys.Control | Keys.B: AddBorder(); return true;
            case Keys.Control | Keys.OemPeriod: _surface.RotateImage(true); return true;
            case Keys.Control | Keys.Oemcomma: _surface.RotateImage(false); return true;
            case Keys.Control | Keys.D0 or Keys.Control | Keys.NumPad0: _surface.Zoom = 1f; return true;
            case Keys.Control | Keys.D9 or Keys.Control | Keys.NumPad9: ZoomToFit(); return true;
            case Keys.Control | Keys.Oemplus or Keys.Control | Keys.Add: ZoomStep(1); return true;
            case Keys.Control | Keys.OemMinus or Keys.Control | Keys.Subtract: ZoomStep(-1); return true;
        }

        // Il resto vale solo quando il fuoco è sulla superficie, non mentre si scrive in una casella
        if (!_surface.Focused) return base.ProcessCmdKey(ref msg, keyData);

        if (_surface.HasText)
        {
            switch (keyData)
            {
                case Keys.Control | Keys.C: CopyRecognizedText(); return true;
                case Keys.Control | Keys.A: _surface.SelectAllText(); return true;
                case Keys.Escape: _surface.HideText(); ShowMessage("", null); return true;
            }
        }

        bool shift = (keyData & Keys.Shift) != 0, ctrl = (keyData & Keys.Control) != 0;
        float step = shift ? 10 : 1;
        switch (keyData & ~Keys.Shift)
        {
            case Keys.Control | Keys.Z: if (shift) _surface.Redo(); else _surface.Undo(); return true;
            case Keys.Control | Keys.Y: _surface.Redo(); return true;
            case Keys.Control | Keys.C: _surface.CopySelection(); return true;
            case Keys.Control | Keys.X: _surface.CutSelection(); return true;
            case Keys.Control | Keys.V: _surface.Paste(); return true;
            case Keys.Control | Keys.D: _surface.Duplicate(); return true;
            case Keys.Control | Keys.A: _surface.SelectAll(); return true;
            case Keys.Delete: _surface.DeleteSelection(); return true;
            case Keys.Tab:
                if (_surface.Tool == ToolKind.CutOut) _surface.ToggleCutDirection();
                else _surface.SelectNext();
                return true;
            case Keys.Home: _surface.Reorder(int.MaxValue); return true;
            case Keys.End: _surface.Reorder(int.MinValue); return true;
            case Keys.PageUp: _surface.Reorder(1); return true;
            case Keys.PageDown: _surface.Reorder(-1); return true;
            case Keys.Left: _surface.Nudge(-step, 0); return true;
            case Keys.Right: _surface.Nudge(step, 0); return true;
            case Keys.Up: _surface.Nudge(0, -step); return true;
            case Keys.Down: _surface.Nudge(0, step); return true;
            case Keys.Control | Keys.Left: _surface.NudgeSize(-step, 0); return true;
            case Keys.Control | Keys.Right: _surface.NudgeSize(step, 0); return true;
            case Keys.Control | Keys.Up: _surface.NudgeSize(0, -step); return true;
            case Keys.Control | Keys.Down: _surface.NudgeSize(0, step); return true;
            case Keys.Enter:
                if (_surface.EndPolyline()) return true;
                if (_surface.Tool is ToolKind.Crop or ToolKind.CutOut) ApplyImageTool();
                else _surface.CreateDefault();
                return true;
            case Keys.Escape:
                if (_surface.EndPolyline()) return true;
                if (_surface.Tool is ToolKind.Crop or ToolKind.CutOut) CancelImageTool();
                else if (_surface.Tool != ToolKind.Select) _surface.Tool = ToolKind.Select;
                else _surface.SelectItems([]);
                return true;
            case Keys.C: _surface.Tool = ToolKind.Crop; return true;
            case Keys.X: _surface.Tool = ToolKind.CutOut; return true;
            case Keys.Z: ResizeImage(); return true;
        }

        if (!ctrl && !shift)
        {
            // 1–9: stile rapido dello strumento (o degli oggetti selezionati)
            if (keyData is >= Keys.D1 and <= Keys.D9 or >= Keys.NumPad1 and <= Keys.NumPad9)
            {
                ApplyPresetNumber(keyData >= Keys.NumPad1 ? keyData - Keys.NumPad0 : keyData - Keys.D0);
                return true;
            }
            foreach (var (tool, key) in Tools)
            {
                if (key != keyData) continue;
                if (tool == ToolKind.Stamp) ShowStampPicker();
                else _surface.Tool = tool;
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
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

    // ---- trascinamento di file e chiusura --------------------------------------------------

    protected override void OnDragEnter(DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy;
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] files) return;
        foreach (string file in files.Where(ImageWriter.IsImageFile))
        {
            try
            {
                _surface.AddImage(ImageWriter.Load(file), _surface.VisibleCenter());
            }
            catch (Exception ex)
            {
                Log.Error("File trascinato non leggibile: " + file, ex);
            }
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        LayoutSurface();
        Activate();
        _surface.Focus();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _surface.CommitText();
        if (_surface.Modified && !_discardChanges)
        {
            if (e.CloseReason is CloseReason.UserClosing or CloseReason.None)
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
        base.OnFormClosing(e);
    }

    /// <summary>
    /// Salva e chiude l'editor. Se il salvataggio non riesce (o viene annullato) chiede se chiudere senza salvare.
    /// </summary>
    /// <param name="copy">Copia l'immagine negli appunti dopo il salvataggio, che con "copia il percorso" li sovrascriverebbe.</param>
    private async Task SaveThenCloseAsync(bool copy = false)
    {
        if (_closing) return;
        _closing = true;
        _autoSave.Stop();
        try
        {
            while (_saving) await Task.Delay(50);
            if (IsDisposed) return;
            _surface.CommitText();
            bool failed = _surface.Modified && !await SaveAsync(false);
            if (IsDisposed) return;
            if (copy)
            {
                try
                {
                    CopyRendered();
                }
                catch (Exception ex)
                {
                    // Senza copia la finestra resta aperta: chiudendo si perderebbe ciò che si voleva incollare
                    Log.Error("Copia negli appunti dall'editor fallita", ex);
                    MessageBox.Show(this, ex.Message, L.T("dest.failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }
            if (failed)
            {
                if (MessageBox.Show(this, L.T("editor.closeUnsaved", _title), "SnapEight", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                _discardChanges = true;
            }
        }
        finally
        {
            _closing = false;
        }
        if (!IsDisposed) Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _autoSave.Dispose();
            _surface.Dispose();
            foreach (var strip in new ToolStrip[] { _top, _props, _toolBar })
            {
                foreach (ToolStripItem item in strip.Items) item.Image?.Dispose();
            }
        }
        base.Dispose(disposing);
    }
}
