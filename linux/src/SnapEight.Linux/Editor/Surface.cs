using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using SnapEight.App;
using SnapEight.Compat;
using SnapEight.Output;
using Brushes = System.Drawing.Brushes;
using Color = System.Drawing.Color;
using Pen = System.Drawing.Pen;
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;

namespace SnapEight.Editor;

/// <summary>
/// La superficie dell'editor: immagine di sfondo, oggetti in ordine Z, selezione, strumento corrente, zoom e cronologia.
/// Il controllo è grande quanto l'immagine per lo zoom; lo scorrimento è del pannello che lo contiene.
/// </summary>
internal sealed class Surface : CanvasControl, IDisposable
{
    private enum Drag { None, Move, Handle, Create, Band, Crop, CropHandle, CropMove, Cut, CutEdge, CutMove, Text }

    private float HandleSize => 7f * DeviceDpi / 96;
    private static readonly List<Drawable> ClipboardItems = [];
    private const string ClipboardMarker = "application/x-snapeight-objects";

    /// <summary>Serve solo a misurare i testi.</summary>
    private static readonly Bitmap Measuring = new(1, 1);

    private readonly UndoStack _history = new();
    private readonly List<Bitmap> _ownedImages = [];
    private int _imageVersion;
    // Sfondo composto (immagine più immagini inserite) e ciò da cui è stato fatto
    private Bitmap? _composite;
    private Bitmap? _compositeBase;
    private List<(Bitmap, RectangleF)> _compositeParts = [];
    private int _compositeVersion;
    private float _zoom = 1f;
    private ToolKind _tool = ToolKind.Select;

    private Drag _drag;
    private PointF _dragStart, _dragLast;
    private int _handle;
    private int _cropHandle;
    private Rectangle _cropStart;
    private int _cutEdge;
    private Rectangle _cutStart;
    /// <summary>Il rettangolo disegnato per il ritaglio inverso: la striscia ne prende le righe, o le colonne se verticale.</summary>
    private Rectangle? _cutRect;
    private Drawable? _handleStart;
    private EditorState? _before;
    private bool _dragChanged;
    private RectangleF _band;
    private TextBox? _textBox;
    private TextDrawable? _textItem;
    private EditorState? _textBefore;
    private PolylineDrawable? _building;
    private EditorState? _buildBefore;
    private TextLayer? _text;
    private int _textAnchor;
    private readonly TextureBrush _checker = CreateChecker(AppTheme.Current.Dark);

    public Bitmap Image { get; private set; }
    public List<Drawable> Items { get; private set; } = [];
    public List<Drawable> Selection { get; } = [];
    public Dictionary<ToolKind, Style> ToolStyles { get; } = [];
    public int StepStart { get; set; } = 1;

    /// <summary>Ci sono modifiche non salvate. Ogni nuova modifica fa avanzare <see cref="ChangeCount"/>.</summary>
    public bool Modified
    {
        get => _modified;
        set
        {
            if (value) ChangeCount++;
            _modified = value;
        }
    }
    private bool _modified;

    /// <summary>Contatore delle modifiche: chi salva capisce se nel frattempo è cambiato qualcosa.</summary>
    public int ChangeCount { get; private set; }

    /// <summary>Un'operazione col mouse o una scrittura è in corso: non è il momento di salvare (il rendering la chiuderebbe).</summary>
    public bool IsBusy => _textBox is not null || _building is not null || _drag != Drag.None;

    /// <summary>
    /// Gli oggetti appena inseriti, in attesa di conferma: in alto a destra compaiono ✓ (conferma) e ✗ (toglie).
    /// Restano in attesa finché sono selezionati; si possono spostare e ridimensionare prima di confermare.
    /// </summary>
    internal IReadOnlyList<Drawable>? Pending => PendingVisible ? _pending : null;
    private List<Drawable>? _pending;
    public Rectangle? CropArea { get; private set; }
    /// <summary>Ritaglio inverso: vero se la striscia è una colonna (sinistra e destra si uniscono).</summary>
    public bool CutVertical { get; private set; }

    /// <summary>La striscia da togliere col ritaglio inverso, a tutta larghezza (o tutta altezza), o null.</summary>
    public Rectangle? CutArea
    {
        get
        {
            if (_cutRect is not { } r) return null;
            var area = CutVertical ? new Rectangle(r.X, 0, r.Width, Image.Height) : new Rectangle(0, r.Y, Image.Width, r.Height);
            area.Intersect(FullImage);
            return area.Width > 0 && area.Height > 0 ? area : null;
        }
    }

    /// <summary>La striscia c'è e lascia almeno un pixel di immagine.</summary>
    public bool CanApplyCutOut => CutArea is { } a && (CutVertical ? a.Width < Image.Width : a.Height < Image.Height);
    /// <summary>Il timbro che lo strumento Timbro mette a ogni clic.</summary>
    public StampRef? CurrentStamp { get; set; }
    /// <summary>Fattore della dimensione iniziale dei timbri (1 = 100%).</summary>
    public float StampScale { get; set; } = 1f;

    /// <summary>Selezione, cronologia, strumento o immagine sono cambiati: la finestra aggiorna barre e titolo.</summary>
    public event EventHandler? StateChanged;
    public event EventHandler<Point>? MenuRequested;
    /// <summary>Clic con lo strumento Timbro senza un timbro scelto: la finestra apre il selettore.</summary>
    public event EventHandler? StampRequested;
    /// <summary>La tela si è allargata per contenere le immagini inserite; il punto è lo spostamento del contenuto.</summary>
    public event EventHandler<Point>? CanvasGrown;

    public Surface(Bitmap image)
    {
        Image = image;
        foreach (ToolKind tool in Enum.GetValues<ToolKind>()) ToolStyles[tool] = Style.DefaultFor(tool);
        UpdateSize();
    }

    public bool CanUndo => _history.CanUndo;
    public bool CanRedo => _history.CanRedo;
    public bool IsEditingText => _textBox is not null;

    // ---- testo riconosciuto (OCR) sopra l'immagine ----------------------------------------

    /// <summary>Le parole riconosciute sono evidenziate e selezionabili: il mouse seleziona testo invece di usare gli strumenti.</summary>
    public bool HasText => _text is not null;
    /// <summary>La selezione, o tutto il testo se non c'è una selezione.</summary>
    public string TextToCopy => _text?.TextToCopy ?? "";
    public bool HasTextSelection => _text?.HasSelection == true;

    public void ShowText(TextLayer layer)
    {
        CommitText();
        EndPolyline();
        _drag = Drag.None;
        SelectItems([]);
        _text = layer;
        Cursor = Cursors.Default;
        Invalidate();
        OnStateChanged();
    }

    public void HideText()
    {
        if (_text is null) return;
        _text = null;
        if (_drag == Drag.Text) _drag = Drag.None;
        Cursor = _tool == ToolKind.Select ? Cursors.Default : Cursors.Cross;
        Invalidate();
        OnStateChanged();
    }

    public void SelectAllText()
    {
        _text?.SelectAll();
        Invalidate();
    }

    public ToolKind Tool
    {
        get => _tool;
        set
        {
            CommitText();
            EndPolyline();
            HideText();
            _tool = value;
            ResetToolAreas();
            Cursor = value == ToolKind.Select ? Cursors.Default : Cursors.Cross;
            Invalidate();
            OnStateChanged();
        }
    }

    public float Zoom
    {
        get => _zoom;
        set
        {
            CommitText();
            float max = 32000f / Math.Max(Image.Width, Image.Height);
            _zoom = Math.Clamp(value, 0.05f, Math.Min(8f, max));
            UpdateSize();
            OnStateChanged();
        }
    }

    private Rectangle FullImage => new(Point.Empty, Image.Size);

    /// <summary>Cornice di ritaglio a tutta immagine (se lo strumento è Ritaglia) e nessuna striscia di ritaglio inverso.</summary>
    private void ResetToolAreas()
    {
        CropArea = Tool == ToolKind.Crop ? FullImage : null;
        _cutRect = null;
    }

    private int CutAxisSize => CutVertical ? Image.Width : Image.Height;

    /// <summary>Il rettangolo con l'intervallo [start, end) sull'asse della striscia.</summary>
    private Rectangle WithCutRange(Rectangle r, int start, int end) => CutVertical
        ? Rectangle.FromLTRB(start, r.Top, end, r.Bottom)
        : Rectangle.FromLTRB(r.Left, start, r.Right, end);

    /// <summary>Maniglia i (0 inizio, 1 fine) della striscia, in pixel del controllo: al centro del bordo.</summary>
    private RectangleF CutHandleRect(Rectangle a, int i)
    {
        var p = CutVertical
            ? new PointF((i == 0 ? a.Left : a.Right) * _zoom, Height / 2f)
            : new PointF(Width / 2f, (i == 0 ? a.Top : a.Bottom) * _zoom);
        float x = Math.Clamp(p.X - HandleSize / 2, 0, Math.Max(0, Width - HandleSize));
        float y = Math.Clamp(p.Y - HandleSize / 2, 0, Math.Max(0, Height - HandleSize));
        return new RectangleF(x, y, HandleSize, HandleSize);
    }

    /// <summary>Il bordo della striscia sotto il puntatore (0 inizio, 1 fine) o -1: si prende in tutta la sua lunghezza.</summary>
    private int CutEdgeAt(Point client)
    {
        if (CutArea is not { } a) return -1;
        float v = CutVertical ? client.X : client.Y;
        float s = (CutVertical ? a.Left : a.Top) * _zoom, e = (CutVertical ? a.Right : a.Bottom) * _zoom;
        float ds = Math.Abs(v - s), de = Math.Abs(v - e);
        if (Math.Min(ds, de) > HandleSize) return -1;
        return de <= ds ? 1 : 0;
    }

    /// <summary>Posizione (in pixel del controllo) della maniglia i della cornice di ritaglio: 0 NO, 1 N, 2 NE, 3 E, 4 SE, 5 S, 6 SO, 7 O.</summary>
    private PointF CropHandlePoint(Rectangle a, int i)
    {
        float l = a.Left * _zoom, r = a.Right * _zoom, t = a.Top * _zoom, b = a.Bottom * _zoom;
        float cx = (l + r) / 2, cy = (t + b) / 2;
        return i switch
        {
            0 => new PointF(l, t), 1 => new PointF(cx, t), 2 => new PointF(r, t), 3 => new PointF(r, cy),
            4 => new PointF(r, b), 5 => new PointF(cx, b), 6 => new PointF(l, b), _ => new PointF(l, cy),
        };
    }

    private RectangleF CropHandleRect(Rectangle a, int i)
    {
        var p = CropHandlePoint(a, i);
        float x = Math.Clamp(p.X - HandleSize / 2, 0, Math.Max(0, Width - HandleSize));
        float y = Math.Clamp(p.Y - HandleSize / 2, 0, Math.Max(0, Height - HandleSize));
        return new RectangleF(x, y, HandleSize, HandleSize);
    }

    private int CropHandleAt(Point client)
    {
        if (CropArea is not { } area) return -1;
        for (int i = 7; i >= 0; i--)
        {
            var r = CropHandleRect(area, i);
            if (Math.Abs(r.X + r.Width / 2 - client.X) <= HandleSize && Math.Abs(r.Y + r.Height / 2 - client.Y) <= HandleSize) return i;
        }
        return -1;
    }

    private void UpdateSize()
    {
        PixelSize = new Size((int)Math.Ceiling(Image.Width * _zoom), (int)Math.Ceiling(Image.Height * _zoom));
    }

    private void OnStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    private PointF ToImage(Point client) => new(client.X / _zoom, client.Y / _zoom);
    private PointF ToClient(PointF image) => new(image.X * _zoom, image.Y * _zoom);

    // ---- cronologia ------------------------------------------------------------------------

    private EditorState Snapshot() =>
        new(Items.ConvertAll(item => item.Clone()), [.. Selection.Select(item => Items.IndexOf(item)).Where(i => i >= 0)], Image);

    private void Commit(string key, EditorState before)
    {
        // L'allargamento della tela fa parte dello stesso passo: un Annulla toglie entrambe le cose
        var grown = GrowCanvasToFit();
        KeepImagesAtBottom();
        _history.Push(new Edit(key, before, Snapshot()), Image);
        Modified = true;
        if (Items.Count > before.Items.Count && Selection.Count > 0) _pending = [.. Selection];
        if (grown is { } offset)
        {
            HideText();
            ResetToolAreas();
            UpdateSize();
            CanvasGrown?.Invoke(this, offset);
        }
        Invalidate();
        OnStateChanged();
    }

    /// <summary>
    /// Le immagini inserite stanno sullo stesso livello dello sfondo: in testa all'elenco (nel loro ordine),
    /// sotto tutte le annotazioni.
    /// </summary>
    private void KeepImagesAtBottom() => Items = [.. Items.OrderBy(item => item is ImageDrawable ? 0 : 1)];

    /// <summary>
    /// Lo sfondo su cui lavorano evidenziatore, offuscamento, lente ed Estrai testo: l'immagine più quelle inserite.
    /// Senza immagini inserite è <see cref="Image"/>. La bitmap resta della superficie.
    /// </summary>
    internal Bitmap Composite()
    {
        var parts = Items.OfType<ImageDrawable>().Select(item => (item.Image, item.Bounds)).ToList();
        if (parts.Count == 0) return Image;
        if (_composite is not null && ReferenceEquals(_compositeBase, Image) && _compositeParts.SequenceEqual(parts)) return _composite;

        // Trascinando un'immagine si ridisegna sulla stessa bitmap
        if (_composite?.Size != Image.Size)
        {
            _composite?.Dispose();
            _composite = new Bitmap(Image.Width, Image.Height, PixelFormat.Format32bppArgb);
        }
        using (var g = Graphics.FromImage(_composite))
        {
            DrawBackground(g);
            var context = new DrawContext(Image, _imageVersion, StepStart);
            foreach (var picture in Items.OfType<ImageDrawable>()) picture.Draw(g, context);
        }
        _compositeBase = Image;
        _compositeParts = parts;
        _compositeVersion++;
        return _composite;
    }

    /// <summary>L'immagine di sfondo pixel per pixel; poi il disegno passa alle impostazioni degli oggetti.</summary>
    private void DrawBackground(Graphics g)
    {
        g.CompositingMode = CompositingMode.SourceCopy;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(Image, new Rectangle(Point.Empty, Image.Size), new Rectangle(Point.Empty, Image.Size), GraphicsUnit.Pixel);
        g.CompositingMode = CompositingMode.SourceOver;
        g.PixelOffsetMode = PixelOffsetMode.Default;
        g.SmoothingMode = SmoothingMode.AntiAlias;
    }

    private DrawContext CreateDrawContext()
    {
        // Lo sfondo composto si prepara solo se c'è uno strumento che lo legge
        var background = Items.Any(item => item is HighlightDrawable or ObfuscateDrawable or MagnifierDrawable) ? Composite() : Image;
        // Versioni pari per l'immagine, dispari per il composto: la cache dell'offuscamento non le confonde
        int version = ReferenceEquals(background, Image) ? _imageVersion * 2 : _compositeVersion * 2 + 1;
        return new DrawContext(background, version, StepStart);
    }

    /// <summary>
    /// Allarga la tela (con una zona trasparente) finché contiene tutti gli oggetti (<see cref="Drawable.ContentBounds"/>). Non la restringe mai.
    /// Restituisce di quanto si è spostato il contenuto verso destra e verso il basso, o null se non è cambiato nulla.
    /// </summary>
    private Point? GrowCanvasToFit()
    {
        var target = ImageOps.CanvasToFit(Image.Size, Items.Select(item => item.ContentBounds));
        if (target.Size == Image.Size) return null;
        var offset = new Point(-target.X, -target.Y);
        App.Log.Info($"Tela allargata da {Image.Width}x{Image.Height} a {target.Width}x{target.Height}");
        Image = ImageOps.ExpandCanvas(Image, target.Size, offset);
        _imageVersion++;
        if (offset != Point.Empty) Items.ForEach(item => item.Map(p => new PointF(p.X + offset.X, p.Y + offset.Y)));
        return offset;
    }

    private void Restore(EditorState state)
    {
        CommitText();
        Items = state.Items.ConvertAll(item => item.Clone());
        _pending = null;
        Selection.Clear();
        Selection.AddRange(state.Selection.Where(i => i < Items.Count).Select(i => Items[i]));
        if (!ReferenceEquals(Image, state.Image))
        {
            Image = state.Image;
            _imageVersion++;
            HideText();
            UpdateSize();
        }
        ResetToolAreas();
        Modified = true;
        Invalidate();
        OnStateChanged();
    }

    public void Undo()
    {
        CommitText();
        EndPolyline();
        if (_history.Undo() is { } state) Restore(state);
    }

    public void Redo()
    {
        CommitText();
        EndPolyline();
        if (_history.Redo() is { } state) Restore(state);
    }

    /// <summary>Esegue una modifica annullabile. I passi consecutivi con la stessa chiave non vuota diventano uno solo.</summary>
    public void Apply(string key, Action mutate)
    {
        CommitText();
        EndPolyline();
        var before = Snapshot();
        mutate();
        Commit(key, before);
    }

    // ---- comandi sugli oggetti -------------------------------------------------------------

    public void SelectItems(IEnumerable<Drawable> items)
    {
        Selection.Clear();
        Selection.AddRange(items);
        if (_pending is not null && !(_pending.Count == Selection.Count && _pending.All(Selection.Contains))) _pending = null;
        _history.Seal();
        Invalidate();
        OnStateChanged();
    }

    public void SelectAll() => SelectItems(Items);

    public void SelectNext()
    {
        if (Items.Count == 0) return;
        int index = Selection.Count == 0 ? -1 : Items.IndexOf(Selection[^1]);
        SelectItems([Items[(index + 1) % Items.Count]]);
    }

    private bool PendingVisible =>
        _pending is { Count: > 0 } pending && _drag == Drag.None && pending.All(Items.Contains) &&
        pending.Count == Selection.Count && pending.All(Selection.Contains);

    /// <summary>✓: l'oggetto appena inserito resta dov'è e si deseleziona.</summary>
    public void ConfirmPending()
    {
        CommitText();
        _pending = null;
        SelectItems([]);
        Invalidate();
    }

    /// <summary>✗: l'oggetto appena inserito si toglie (un passo di cronologia, si può annullare).</summary>
    public void CancelPending()
    {
        var pending = _pending;
        CommitText();
        _pending = null;
        if (pending is null || !pending.Any(Items.Contains))
        {
            Invalidate();
            return;
        }
        Apply("", () =>
        {
            Items.RemoveAll(pending.Contains);
            Selection.Clear();
        });
    }

    /// <summary>I due pulsanti sopra l'angolo in alto a destra degli oggetti in attesa (coordinate della superficie).</summary>
    private (Rectangle Confirm, Rectangle Cancel)? PendingButtons()
    {
        if (!PendingVisible) return null;
        var area = _pending!.Select(item => item.Bounds).Aggregate(RectangleF.Union);
        area = RectangleF.FromLTRB(Math.Min(area.Left, area.Right), Math.Min(area.Top, area.Bottom), Math.Max(area.Left, area.Right), Math.Max(area.Top, area.Bottom));
        int size = 24 * DeviceDpi / 96, gap = 6 * DeviceDpi / 96;
        int right = (int)Math.Round(area.Right * _zoom), top = (int)Math.Round(area.Top * _zoom);
        int x = Math.Clamp(right - size, size + gap + 2, Math.Max(size + gap + 2, Width - size - 2));
        int y = Math.Clamp(top - size - gap, 2, Math.Max(2, Height - size - 2));
        return (new Rectangle(x, y, size, size), new Rectangle(x - size - gap, y, size, size));
    }

    private void DrawPendingButtons(Graphics g)
    {
        if (PendingButtons() is not { } buttons) return;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        DrawRoundButton(g, buttons.Confirm, Color.FromArgb(34, 160, 80), confirm: true);
        DrawRoundButton(g, buttons.Cancel, Color.FromArgb(205, 43, 43), confirm: false);
        g.SmoothingMode = SmoothingMode.None;
    }

    private static void DrawRoundButton(Graphics g, Rectangle r, Color fill, bool confirm)
    {
        using (var shadow = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillEllipse(shadow, r.X, r.Y + 1.5f, r.Width, r.Height);
        using (var brush = new SolidBrush(fill)) g.FillEllipse(brush, r);
        using var ring = new Pen(Color.White, Math.Max(1.5f, r.Width / 14f));
        g.DrawEllipse(ring, r);
        using var pen = new Pen(Color.White, Math.Max(2f, r.Width / 9f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float s = r.Width;
        if (confirm)
        {
            g.DrawLines(pen, [new PointF(r.X + s * 0.28f, r.Y + s * 0.52f), new PointF(r.X + s * 0.44f, r.Y + s * 0.68f), new PointF(r.X + s * 0.73f, r.Y + s * 0.35f)]);
        }
        else
        {
            g.DrawLine(pen, r.X + s * 0.33f, r.Y + s * 0.33f, r.X + s * 0.67f, r.Y + s * 0.67f);
            g.DrawLine(pen, r.X + s * 0.67f, r.Y + s * 0.33f, r.X + s * 0.33f, r.Y + s * 0.67f);
        }
    }

    public void DeleteSelection()
    {
        if (Selection.Count == 0) return;
        Apply("", () =>
        {
            Items.RemoveAll(Selection.Contains);
            Selection.Clear();
        });
    }

    public void Nudge(float dx, float dy)
    {
        if (Selection.Count == 0) return;
        Apply("nudge", () => Selection.ForEach(item => item.Offset(dx, dy)));
    }

    public void NudgeSize(float dw, float dh)
    {
        if (Selection.Count == 0) return;
        Apply("nudgeSize", () =>
        {
            foreach (var item in Selection)
            {
                var b = item.Bounds;
                item.SetBounds(new RectangleF(b.X, b.Y, Math.Max(1, b.Width + dw), Math.Max(1, b.Height + dh)), item.Clone());
            }
        });
    }

    /// <summary>Ordine Z: +1 avanti, -1 indietro, int.MaxValue in primo piano, int.MinValue in fondo.</summary>
    public void Reorder(int direction)
    {
        if (Selection.Count == 0) return;
        Apply("", () =>
        {
            var selected = Items.Where(Selection.Contains).ToList();
            if (direction is int.MaxValue or int.MinValue)
            {
                Items.RemoveAll(Selection.Contains);
                Items.InsertRange(direction == int.MaxValue ? Items.Count : 0, selected);
                return;
            }
            if (direction < 0) selected.Reverse();
            foreach (var item in direction > 0 ? Enumerable.Reverse(selected) : selected)
            {
                int index = Items.IndexOf(item), target = index + Math.Sign(direction);
                if (target < 0 || target >= Items.Count || Selection.Contains(Items[target])) continue;
                (Items[index], Items[target]) = (Items[target], Items[index]);
            }
        });
    }

    public void Duplicate()
    {
        if (Selection.Count == 0) return;
        Apply("", () =>
        {
            var copies = Selection.ConvertAll(item => item.Clone());
            copies.ForEach(copy => copy.Offset(10, 10));
            Items.AddRange(copies);
            Selection.Clear();
            Selection.AddRange(copies);
        });
    }

    /// <summary>Cambia una proprietà degli oggetti selezionati e la ricorda come predefinita dello strumento.</summary>
    public void ChangeStyle(string property, Action<Style> change)
    {
        foreach (var tool in Selection.Select(item => item.Kind).Append(Tool).Distinct()) change(ToolStyles[tool]);
        if (Selection.Count == 0)
        {
            OnStateChanged();
            return;
        }
        Apply("style:" + property, () =>
        {
            Selection.ForEach(item => change(item.Style));
            FitTexts(Selection);
        });
    }

    /// <summary>Dopo un cambio di stile (carattere più grande, grassetto…) i testi non devono restare tagliati.</summary>
    private void FitTexts(IEnumerable<Drawable> items)
    {
        using var g = Graphics.FromImage(Measuring);
        foreach (var text in items.OfType<TextDrawable>()) text.GrowToFit(g);
    }

    /// <summary>
    /// Applica uno stile rapido: diventa lo stile dello strumento e, se sono selezionati oggetti di quel tipo, anche il loro.
    /// </summary>
    public void ApplyPreset(ToolKind tool, Style preset)
    {
        ToolStyles[tool] = preset.Clone();
        var targets = Selection.Where(item => item.Kind == tool).ToList();
        if (targets.Count == 0)
        {
            Invalidate();
            OnStateChanged();
            return;
        }
        Apply("", () =>
        {
            targets.ForEach(item => item.Style = preset.Clone());
            FitTexts(targets);
        });
    }

    /// <summary>Gira dall'altra parte le parentesi graffe selezionate.</summary>
    public void FlipBraces()
    {
        if (!Selection.Any(item => item is BraceDrawable)) return;
        Apply("", () =>
        {
            foreach (var brace in Selection.OfType<BraceDrawable>()) brace.Flip = !brace.Flip;
        });
    }

    public void CopySelection()
    {
        if (Selection.Count == 0) return;
        ClipboardItems.Clear();
        ClipboardItems.AddRange(Items.Where(Selection.Contains).Select(item => item.Clone()));
        _ = CopyMarkerAsync();
    }

    private static async Task CopyMarkerAsync()
    {
        try { await Clipboard.SetMarkerAsync(ClipboardMarker); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { Log.Error("Copia degli oggetti negli appunti fallita", ex); }
    }

    public void CutSelection()
    {
        CopySelection();
        DeleteSelection();
    }

    /// <summary>Incolla, in ordine di priorità: oggetti dell'editor, immagine o file immagine, testo.</summary>
    public async Task PasteAsync()
    {
        var center = VisibleCenter();
        string[] types = await Clipboard.TypesAsync();
        if (_disposed) return;
        if (types.Contains(ClipboardMarker) && ClipboardItems.Count > 0)
        {
            Apply("", () =>
            {
                var copies = ClipboardItems.ConvertAll(item => item.Clone());
                copies.ForEach(copy => copy.Offset(10, 10));
                Items.AddRange(copies);
                Selection.Clear();
                Selection.AddRange(copies);
            });
            return;
        }
        if (await Clipboard.GetImageAsync(types) is { } image)
        {
            if (_disposed) return;
            AddImage(image, center);
            return;
        }
        if (await Clipboard.GetTextAsync(types) is { Length: > 0 } text && !_disposed)
        {
            Apply("", () =>
            {
                var item = new TextDrawable { Style = ToolStyles[ToolKind.Text].Clone(), Text = text, Bounds = new RectangleF(center.X - 80, center.Y - 15, 160, 30) };
                using var g = Graphics.FromImage(Measuring);
                item.GrowToFit(g);
                Items.Add(item);
                Selection.Clear();
                Selection.Add(item);
            });
        }
    }

    /// <summary>
    /// Mette gli oggetti letti da un PNG modificabile (<see cref="EditorProject"/>): sono lo stato di partenza,
    /// senza passo di cronologia. Le loro immagini diventano della superficie.
    /// </summary>
    public void LoadItems(IEnumerable<Drawable> items, int stepStart)
    {
        Items = [.. items];
        KeepImagesAtBottom();
        StepStart = stepStart;
        foreach (var image in Items.OfType<ImageDrawable>().Select(item => item.Image).Distinct())
        {
            if (!_ownedImages.Contains(image)) _ownedImages.Add(image);
        }
        Modified = false;
        Invalidate();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Aggiunge un'immagine come oggetto, a dimensione originale e centrata nel punto dato.</summary>
    public void AddImage(Bitmap image, PointF center)
    {
        _ownedImages.Add(image);
        Apply("", () =>
        {
            var item = new ImageDrawable(image) { Bounds = new RectangleF(center.X - image.Width / 2f, center.Y - image.Height / 2f, image.Width, image.Height) };
            Items.Add(item);
            Selection.Clear();
            Selection.Add(item);
        });
    }

    /// <summary>Il riquadro che fa scorrere la superficie: serve a sapere quale parte si vede.</summary>
    public Avalonia.Visual? Viewport { get; set; }

    public PointF VisibleCenter()
    {
        if (Viewport is null) return new PointF(Image.Width / 2f, Image.Height / 2f);
        var center = CenterIn(Viewport);
        return new PointF(center.X / _zoom, center.Y / _zoom);
    }

    /// <summary>Invio: disegna l'oggetto dello strumento corrente a 160×80 al centro della vista.</summary>
    public void CreateDefault()
    {
        if (Tool is ToolKind.Select or ToolKind.Crop or ToolKind.CutOut or ToolKind.Freehand or ToolKind.Polyline) return;
        var center = VisibleCenter();
        var before = Snapshot();
        if (Tool == ToolKind.Stamp)
        {
            if (CurrentStamp is null) StampRequested?.Invoke(this, EventArgs.Empty);
            else Finish(Create(Tool, center), before);
            return;
        }
        var item = Create(Tool, new PointF(center.X - 80, center.Y - 40));
        Shape(item, new PointF(center.X - 80, center.Y - 40), new PointF(center.X + 80, center.Y + 40), false);
        Finish(item, before);
    }

    // ---- operazioni sull'immagine ----------------------------------------------------------

    /// <param name="pixels">Cosa fare ai pixel di ogni immagine inserita, prima che <paramref name="map"/> ne sposti il riquadro.</param>
    private void ReplaceImage(Bitmap image, Func<PointF, PointF> map, Func<Drawable, bool>? keep = null, Action<ImageDrawable>? pixels = null)
    {
        Apply("", () =>
        {
            if (keep is not null)
            {
                Items.RemoveAll(item => !keep(item));
                Selection.RemoveAll(item => !Items.Contains(item));
            }
            if (pixels is not null)
            {
                foreach (var picture in Items.OfType<ImageDrawable>()) pixels(picture);
            }
            Items.ForEach(item => item.Map(map));
            Image = image;
            _imageVersion++;
        });
        HideText();
        ResetToolAreas();
        UpdateSize();
        OnStateChanged();
    }

    public void ApplyCrop()
    {
        if (CropArea is not { Width: > 0, Height: > 0 } area) return;
        ReplaceImage(ImageOps.Crop(Image, area), p => new PointF(p.X - area.X, p.Y - area.Y), item => item.Bounds.IntersectsWith(area),
            picture => CropPicture(picture, area));
        Tool = ToolKind.Select;
    }

    public void CancelCrop()
    {
        CropArea = null;
        Tool = ToolKind.Select;
    }

    /// <summary>Imposta la striscia del ritaglio inverso dal rettangolo disegnato (coordinate dell'immagine).</summary>
    public void SetCutOut(Rectangle drawn, bool vertical)
    {
        drawn.Intersect(FullImage);
        _cutRect = drawn;
        CutVertical = vertical;
        Invalidate();
        OnStateChanged();
    }

    /// <summary>Tab: la striscia passa da orizzontale a verticale (o il contrario) usando lo stesso rettangolo disegnato.</summary>
    public void ToggleCutDirection()
    {
        CutVertical = !CutVertical;
        Invalidate();
        OnStateChanged();
    }

    /// <summary>Toglie la striscia e unisce le due parti; gli oggetti tutti dentro la striscia spariscono, gli altri seguono la giunzione.</summary>
    public void ApplyCutOut()
    {
        if (!CanApplyCutOut) return;
        var area = CutArea!.Value;
        bool vertical = CutVertical;
        int start = vertical ? area.X : area.Y, length = vertical ? area.Width : area.Height;
        ReplaceImage(ImageOps.CutOut(Image, start, length, vertical),
            p => ImageOps.CutOutPoint(p, start, length, vertical),
            item => !ImageOps.InsideCut(item.Bounds, start, length, vertical),
            picture => CutPicture(picture, start, length, vertical));
        Tool = ToolKind.Select;
    }

    public void CancelCutOut()
    {
        _cutRect = null;
        Tool = ToolKind.Select;
    }

    public void ResizeImage(int width, int height)
    {
        float sx = width / (float)Image.Width, sy = height / (float)Image.Height;
        ReplaceImage(ImageOps.Resize(Image, width, height), p => new PointF(p.X * sx, p.Y * sy));
    }

    public void RotateImage(bool clockwise)
    {
        var size = Image.Size;
        ReplaceImage(ImageOps.Rotate(Image, clockwise), p => ImageOps.RotatePoint(p, size, clockwise),
            pixels: picture => SetPicture(picture, ImageOps.Rotate(picture.Image, clockwise)));
    }

    /// <summary>Nuovi pixel per un'immagine inserita; i passi precedenti della cronologia tengono i vecchi.</summary>
    private void SetPicture(ImageDrawable picture, Bitmap image)
    {
        _ownedImages.Add(image);
        picture.Image = image;
    }

    /// <summary>Ritaglia: dell'immagine inserita resta solo la parte dentro l'area, altrimenti la tela si riallargherebbe.</summary>
    private void CropPicture(ImageDrawable picture, Rectangle area)
    {
        var bounds = picture.Bounds;
        var visible = RectangleF.Intersect(bounds, area);
        if (visible == bounds || visible.Width <= 0 || visible.Height <= 0) return;
        float sx = picture.Image.Width / bounds.Width, sy = picture.Image.Height / bounds.Height;
        int left = Math.Clamp((int)Math.Round((visible.Left - bounds.Left) * sx), 0, picture.Image.Width - 1);
        int top = Math.Clamp((int)Math.Round((visible.Top - bounds.Top) * sy), 0, picture.Image.Height - 1);
        int width = Math.Max(1, (int)Math.Round(visible.Width * sx)), height = Math.Max(1, (int)Math.Round(visible.Height * sy));
        SetPicture(picture, ImageOps.Crop(picture.Image, new Rectangle(left, top, width, height)));
        picture.Bounds = visible;
    }

    /// <summary>Ritaglio inverso: toglie dai pixel dell'immagine inserita la parte di striscia che la attraversa.</summary>
    private void CutPicture(ImageDrawable picture, int start, int length, bool vertical)
    {
        var bounds = picture.Bounds;
        float near = vertical ? bounds.Left : bounds.Top, extent = vertical ? bounds.Width : bounds.Height;
        float from = Math.Max(near, start), to = Math.Min(near + extent, start + length);
        if (to <= from) return;
        int size = vertical ? picture.Image.Width : picture.Image.Height;
        float scale = size / extent;
        int first = (int)Math.Round((from - near) * scale);
        int count = Math.Min((int)Math.Round((to - from) * scale), Math.Min(size - first, size - 1));
        if (count > 0) SetPicture(picture, ImageOps.CutOut(picture.Image, first, count, vertical));
    }

    public void AddBorder(int thickness, Color color) =>
        ReplaceImage(ImageOps.AddBorder(Image, thickness, color), p => new PointF(p.X + thickness, p.Y + thickness));

    /// <summary>L'immagine finale: sfondo più oggetti, senza maniglie.</summary>
    public Bitmap Render()
    {
        CommitText();
        EndPolyline();
        var result = new Bitmap(Image.Width, Image.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(result);
        DrawBackground(g);
        var context = CreateDrawContext();
        foreach (var item in Items) item.Draw(g, context);
        return result;
    }

    /// <summary>Il numero che avrà il prossimo "numero di passo".</summary>
    public int NextStepNumber => StepStart + Items.Count(item => item is StepDrawable);

    // ---- disegno ---------------------------------------------------------------------------

    /// <summary>Il pennello della scacchiera: quadretti da 8 pixel dello schermo, chiari o scuri come il tema.</summary>
    private static TextureBrush CreateChecker(bool dark)
    {
        const int cell = 8;
        using var tile = new Bitmap(cell * 2, cell * 2);
        using (var g = Graphics.FromImage(tile))
        {
            g.Clear(dark ? Color.FromArgb(58, 58, 62) : Color.White);
            using var other = new SolidBrush(dark ? Color.FromArgb(44, 44, 48) : Color.FromArgb(222, 222, 222));
            g.FillRectangle(other, 0, 0, cell, cell);
            g.FillRectangle(other, cell, cell, cell, cell);
        }
        return new TextureBrush(tile);
    }

    protected override void OnPaint(Graphics g)
    {
        var clip = ClientRectangle;
        var source = RectangleF.FromLTRB(
            MathF.Floor(clip.Left / _zoom), MathF.Floor(clip.Top / _zoom),
            Math.Min(Image.Width, MathF.Ceiling(clip.Right / _zoom)), Math.Min(Image.Height, MathF.Ceiling(clip.Bottom / _zoom)));

        // Scacchiera sotto l'immagine: le zone trasparenti (tela allargata, PNG con trasparenza) si riconoscono
        g.FillRectangle(_checker, clip);
        g.ScaleTransform(_zoom, _zoom);
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.InterpolationMode = _zoom >= 1f ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
        if (source.Width > 0 && source.Height > 0) g.DrawImage(Image, source, source, GraphicsUnit.Pixel);

        g.PixelOffsetMode = PixelOffsetMode.Default;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var context = CreateDrawContext();
        var visible = RectangleF.Inflate(source, 2, 2);
        foreach (var item in Items)
        {
            // I numeri di passo si disegnano sempre: ognuno fa avanzare il contatore
            if (item is StepDrawable || item.VisualBounds.IntersectsWith(visible)) item.Draw(g, context);
        }

        g.ResetTransform();
        g.SmoothingMode = SmoothingMode.None;

        if (Tool == ToolKind.Crop && CropArea is { } crop)
        {
            var area = Rectangle.Round(new RectangleF(crop.X * _zoom, crop.Y * _zoom, crop.Width * _zoom, crop.Height * _zoom));
            using var region = new Region(ClientRectangle);
            region.Exclude(area);
            using var dim = new SolidBrush(Color.FromArgb(130, 0, 0, 0));
            g.FillRegion(dim, region);
            using var pen = new Pen(Color.White) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(Pens.Black, area.X, area.Y, area.Width - 1, area.Height - 1);
            g.DrawRectangle(pen, area.X, area.Y, area.Width - 1, area.Height - 1);
            for (int i = 0; i < 8; i++)
            {
                var h = CropHandleRect(crop, i);
                g.FillRectangle(Brushes.White, h);
                g.DrawRectangle(Pens.Black, h.X, h.Y, h.Width, h.Height);
            }
        }

        if (Tool == ToolKind.CutOut && CutArea is { } cut)
        {
            // La striscia che sparirà: scura, con i due bordi tratteggiati e una maniglia al centro di ciascuno
            var area = Rectangle.Round(new RectangleF(cut.X * _zoom, cut.Y * _zoom, cut.Width * _zoom, cut.Height * _zoom));
            using var dim = new SolidBrush(Color.FromArgb(150, 0, 0, 0));
            g.FillRectangle(dim, area);
            using var pen = new Pen(Color.White) { DashStyle = DashStyle.Dash };
            Point a1, a2, b1, b2;
            if (CutVertical)
            {
                a1 = new Point(area.Left, area.Top); a2 = new Point(area.Left, area.Bottom);
                b1 = new Point(area.Right - 1, area.Top); b2 = new Point(area.Right - 1, area.Bottom);
            }
            else
            {
                a1 = new Point(area.Left, area.Top); a2 = new Point(area.Right, area.Top);
                b1 = new Point(area.Left, area.Bottom - 1); b2 = new Point(area.Right, area.Bottom - 1);
            }
            g.DrawLine(Pens.Black, a1, a2); g.DrawLine(pen, a1, a2);
            g.DrawLine(Pens.Black, b1, b2); g.DrawLine(pen, b1, b2);
            for (int i = 0; i < 2; i++)
            {
                var h = CutHandleRect(cut, i);
                g.FillRectangle(Brushes.White, h);
                g.DrawRectangle(Pens.Black, h.X, h.Y, h.Width, h.Height);
            }
        }

        _text?.Draw(g, _zoom);

        if (_drag == Drag.Band)
        {
            var band = Rectangle.Round(new RectangleF(_band.X * _zoom, _band.Y * _zoom, _band.Width * _zoom, _band.Height * _zoom));
            using var fill = new SolidBrush(Color.FromArgb(40, 0, 120, 215));
            g.FillRectangle(fill, band);
            using var edge = new Pen(Color.FromArgb(0, 120, 215));
            g.DrawRectangle(edge, band);
        }

        foreach (var item in Selection) DrawHandles(g, item);
        DrawPendingButtons(g);
    }

    private void DrawHandles(Graphics g, Drawable item)
    {
        if (item is not LineDrawable)
        {
            var b = item.Bounds;
            using var outline = new Pen(Color.FromArgb(0, 120, 215)) { DashStyle = DashStyle.Dash };
            g.DrawRectangle(outline, b.X * _zoom, b.Y * _zoom, b.Width * _zoom, b.Height * _zoom);
        }
        if (Selection.Count != 1) return;
        for (int i = 0; i < item.HandleCount; i++)
        {
            var p = ToClient(item.GetHandle(i));
            var rect = new RectangleF(p.X - HandleSize / 2, p.Y - HandleSize / 2, HandleSize, HandleSize);
            g.FillRectangle(item.AccentHandle(i) ? Brushes.Gold : Brushes.White, rect);
            g.DrawRectangle(Pens.Black, rect.X, rect.Y, rect.Width, rect.Height);
        }
    }

    // ---- mouse -----------------------------------------------------------------------------

    private int HandleAt(Point client)
    {
        if (Selection.Count != 1) return -1;
        var item = Selection[0];
        for (int i = item.HandleCount - 1; i >= 0; i--)
        {
            var p = ToClient(item.GetHandle(i));
            if (Math.Abs(p.X - client.X) <= HandleSize && Math.Abs(p.Y - client.Y) <= HandleSize) return i;
        }
        return -1;
    }

    private Drawable? ItemAt(PointF p)
    {
        float tolerance = 4f / _zoom;
        for (int i = Items.Count - 1; i >= 0; i--)
        {
            if (Items[i].HitTest(p, tolerance)) return Items[i];
        }
        return null;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && PendingButtons() is { } buttons)
        {
            if (buttons.Confirm.Contains(e.Location)) { ConfirmPending(); return; }
            if (buttons.Cancel.Contains(e.Location)) { CancelPending(); return; }
            // Qualsiasi altro clic toglie i pulsanti dal disegno: durante uno spostamento non ci sono
            Invalidate();
        }
        CommitText();
        Focus();
        var p = ToImage(e.Location);
        bool shift = ShiftDown;

        if (e.Button == MouseButtons.Right)
        {
            if (EndPolyline()) return;
            var under = ItemAt(p);
            if (under is not null && !Selection.Contains(under)) SelectItems([under]);
            MenuRequested?.Invoke(this, e.Location);
            return;
        }
        if (e.Button != MouseButtons.Left) return;

        if (_text is { } layer)
        {
            // Modalità testo: clic su una parola la seleziona, il trascinamento estende la selezione, il vuoto deseleziona
            int hit = layer.HitTest(p);
            if (hit >= 0)
            {
                _textAnchor = hit;
                layer.SelectRange(hit, hit);
                _drag = Drag.Text;
            }
            else
            {
                layer.ClearSelection();
            }
            Invalidate();
            return;
        }

        if (_building is { } polyline)
        {
            // Spezzata in costruzione: il clic fissa il vertice mobile e ne aggiunge uno nuovo
            var fixedPoint = polyline.Points[^2];
            var vertex = shift ? Geometry.SnapAngle(fixedPoint, p) : p;
            polyline.Points[^1] = vertex;
            if (Geometry.Distance(vertex, fixedPoint) * _zoom >= 3f) polyline.Points.Add(vertex);
            polyline.UpdateBounds();
            Invalidate();
            return;
        }

        _dragStart = _dragLast = p;
        _dragChanged = false;
        _before = Snapshot();

        if (Tool is not (ToolKind.Crop or ToolKind.CutOut))
        {
            _handle = HandleAt(e.Location);
            if (_handle >= 0)
            {
                _handleStart = Selection[0].Clone();
                _drag = Drag.Handle;
                return;
            }

            var hit = ItemAt(p);
            if (Tool == ToolKind.Select || (hit is not null && Selection.Contains(hit)))
            {
                if (hit is null)
                {
                    if (!shift) SelectItems([]);
                    _band = new RectangleF(p, SizeF.Empty);
                    _drag = Drag.Band;
                    return;
                }
                if (shift)
                {
                    if (!Selection.Remove(hit)) Selection.Add(hit);
                    Invalidate();
                    OnStateChanged();
                }
                else if (!Selection.Contains(hit))
                {
                    SelectItems([hit]);
                }
                _before = Snapshot();
                _drag = Drag.Move;
                return;
            }
        }

        if (Tool == ToolKind.Crop)
        {
            _cropHandle = CropHandleAt(e.Location);
            if (_cropHandle >= 0)
            {
                _cropStart = CropArea!.Value;
                _drag = Drag.CropHandle;
                return;
            }
            if (CropArea is { } current && current.Contains(Point.Round(p)))
            {
                _cropStart = current;
                _drag = Drag.CropMove;
                return;
            }
            CropArea = null;
            _drag = Drag.Crop;
            Invalidate();
            return;
        }

        if (Tool == ToolKind.CutOut)
        {
            _cutEdge = CutEdgeAt(e.Location);
            if (_cutEdge >= 0)
            {
                _cutStart = _cutRect!.Value;
                _drag = Drag.CutEdge;
                return;
            }
            if (CutArea is { } strip && strip.Contains(Point.Round(p)))
            {
                _cutStart = _cutRect!.Value;
                _drag = Drag.CutMove;
                return;
            }
            _cutRect = null;
            _drag = Drag.Cut;
            Invalidate();
            OnStateChanged();
            return;
        }

        if (Tool == ToolKind.Stamp && CurrentStamp is null)
        {
            StampRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        var item = Create(Tool, p);
        switch (item)
        {
            case StepDrawable or StampDrawable:
                Finish(item, _before);
                return;
            case PolylineDrawable polylineItem:
                _building = polylineItem;
                _buildBefore = _before;
                Invalidate();
                OnStateChanged();
                return;
        }
        _drag = Drag.Create;
    }

    /// <summary>true mentre si aggiungono i vertici di una spezzata.</summary>
    public bool IsBuildingPolyline => _building is not null;

    /// <summary>Chiude la spezzata in costruzione (doppio clic, Invio, Esc, clic destro o cambio di strumento). false se non ce n'era una.</summary>
    public bool EndPolyline()
    {
        if (_building is not { } polyline) return false;
        _building = null;
        polyline.Points.RemoveAt(polyline.Points.Count - 1);
        if (polyline.Points.Count < 2)
        {
            Items.Remove(polyline);
            Selection.Remove(polyline);
            Invalidate();
            OnStateChanged();
            return true;
        }
        polyline.UpdateBounds();
        Commit("", _buildBefore!);
        return true;
    }

    private Drawable Create(ToolKind tool, PointF p)
    {
        Drawable item = tool switch
        {
            ToolKind.Ellipse => new EllipseDrawable(),
            ToolKind.Line => new LineDrawable(false),
            ToolKind.Arrow => new LineDrawable(true),
            ToolKind.Freehand => new FreehandDrawable(),
            ToolKind.Text => new TextDrawable(),
            ToolKind.Bubble => new BubbleDrawable(),
            ToolKind.Step => new StepDrawable(),
            ToolKind.Highlight => new HighlightDrawable(),
            ToolKind.Obfuscate => new ObfuscateDrawable(),
            ToolKind.Polyline => new PolylineDrawable(),
            ToolKind.Magnifier => new MagnifierDrawable { Placed = false },
            ToolKind.Brace => new BraceDrawable(),
            ToolKind.Stamp when CurrentStamp is { } stamp => new StampDrawable(stamp),
            _ => new RectDrawable(),
        };
        item.Style = ToolStyles[item.Kind].Clone();
        switch (item)
        {
            case LineDrawable line: line.SetPoints(p, p); break;
            case FreehandDrawable freehand: freehand.Add(p); break;
            case PolylineDrawable polyline:
                // Il primo vertice è fisso, l'ultimo segue il mouse
                polyline.Points.AddRange([p, p]);
                polyline.UpdateBounds();
                break;
            case StepDrawable:
                item.Bounds = new RectangleF(p.X - StepDrawable.DefaultSize / 2, p.Y - StepDrawable.DefaultSize / 2, StepDrawable.DefaultSize, StepDrawable.DefaultSize);
                if (item.Style.StepShape == StepShape.Pin) item.Bounds = new RectangleF(item.Bounds.X, item.Bounds.Y - 6, item.Bounds.Width, item.Bounds.Height + 8);
                break;
            case StampDrawable stampItem:
                var size = Stamps.DefaultSize(stampItem.Stamp, StampScale);
                item.Bounds = new RectangleF(p.X - size.Width / 2, p.Y - size.Height / 2, size.Width, size.Height);
                break;
            default: item.Bounds = new RectangleF(p, SizeF.Empty); break;
        }
        Items.Add(item);
        Selection.Clear();
        Selection.Add(item);
        return item;
    }

    /// <summary>Dà forma all'oggetto in creazione tra il punto di partenza e quello corrente.</summary>
    private static void Shape(Drawable item, PointF start, PointF current, bool shift)
    {
        switch (item)
        {
            case LineDrawable line:
                line.SetPoints(start, shift ? Geometry.SnapAngle(start, current) : current);
                break;
            case FreehandDrawable freehand:
                freehand.Add(current);
                break;
            default:
                if (shift)
                {
                    float side = Math.Max(Math.Abs(current.X - start.X), Math.Abs(current.Y - start.Y));
                    current = new PointF(start.X + Math.Sign(current.X - start.X) * side, start.Y + Math.Sign(current.Y - start.Y) * side);
                }
                item.Bounds = Geometry.FromCorners(start, current);
                if (item is BubbleDrawable bubble) bubble.Tail = new PointF(bubble.Bounds.Left + bubble.Bounds.Width * 0.25f, bubble.Bounds.Bottom + 30);
                break;
        }
    }

    /// <summary>Chiude la creazione: dimensione minima, passo nella cronologia e, per testo e fumetto, apertura della casella di testo.</summary>
    private void Finish(Drawable item, EditorState before)
    {
        switch (item)
        {
            case LineDrawable line when Geometry.Distance(line.Start, line.End) < 5f:
                line.SetPoints(line.Start, new PointF(line.Start.X + 25, line.Start.Y));
                break;
            case TextDrawable text when item.Bounds.Width < 5 || item.Bounds.Height < 5:
                // la larghezza iniziale cresce col carattere: con gli stili grandi il testo non va a capo dopo due parole
                float width = Math.Max(item is BubbleDrawable ? 200 : 160, item.Style.FontPixels * 10);
                text.Bounds = new RectangleF(text.Bounds.Location, new SizeF(width, item.Style.FontPixels * 1.4f + 12 + item.Style.Thickness * 2));
                if (text is BubbleDrawable b) b.Tail = new PointF(b.Bounds.Left + 40, b.Bounds.Bottom + 30);
                break;
            case MagnifierDrawable magnifier:
                magnifier.Place(magnifier.Bounds, Image.Size);
                break;
            case FreehandDrawable or LineDrawable or StepDrawable or TextDrawable or PolylineDrawable or StampDrawable:
                break;
            default:
                if (item.Bounds.Width < 5 && item.Bounds.Height < 5) item.Bounds = new RectangleF(item.Bounds.Location, new SizeF(25, 25));
                break;
        }

        if (item is TextDrawable textItem)
        {
            Invalidate();
            OnStateChanged();
            BeginTextEdit(textItem, before);
            return;
        }
        Commit("", before);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = ToImage(e.Location);
        bool shift = ShiftDown, ctrl = CtrlDown;
        switch (_drag)
        {
            case Drag.None when _building is { } polyline:
                var fixedPoint = polyline.Points[^2];
                polyline.Points[^1] = shift ? Geometry.SnapAngle(fixedPoint, p) : p;
                polyline.UpdateBounds();
                Invalidate();
                return;
            case Drag.None when _text is { } layer:
                Cursor = layer.HitTest(p) >= 0 ? Cursors.IBeam : Cursors.Default;
                return;
            case Drag.Text when _text is { } layer:
                int nearest = layer.Nearest(p);
                if (nearest >= 0) layer.SelectRange(_textAnchor, nearest);
                break;
            case Drag.None:
                UpdateCursor(e.Location, p);
                return;
            case Drag.Move:
                float dx = p.X - _dragLast.X, dy = p.Y - _dragLast.Y;
                if (dx == 0 && dy == 0) return;
                Selection.ForEach(item => item.Offset(dx, dy));
                _dragChanged = true;
                break;
            case Drag.Handle:
                Selection[0].MoveHandle(_handle, _handleStart!, p, shift, ctrl);
                _dragChanged = true;
                break;
            case Drag.Create:
                Shape(Selection[0], _dragStart, p, shift);
                break;
            case Drag.Band:
                _band = Geometry.FromCorners(_dragStart, p);
                break;
            case Drag.Crop:
                var area = Rectangle.Round(Geometry.FromCorners(_dragStart, p));
                area.Intersect(new Rectangle(Point.Empty, Image.Size));
                CropArea = area;
                break;
            case Drag.CropHandle:
                CropArea = ResizeCrop(_cropStart, _cropHandle, p);
                break;
            case Drag.CropMove:
                int mx = (int)Math.Round(p.X - _dragStart.X), my = (int)Math.Round(p.Y - _dragStart.Y);
                CropArea = new Rectangle(
                    Math.Clamp(_cropStart.X + mx, 0, Image.Width - _cropStart.Width),
                    Math.Clamp(_cropStart.Y + my, 0, Image.Height - _cropStart.Height),
                    _cropStart.Width, _cropStart.Height);
                break;
            case Drag.Cut:
                // Il gesto decide: più largo che alto = fascia orizzontale, più alto che largo = colonna
                var drawn = Rectangle.Round(Geometry.FromCorners(_dragStart, p));
                drawn.Intersect(FullImage);
                _cutRect = drawn;
                CutVertical = drawn.Height > drawn.Width;
                break;
            case Drag.CutEdge:
            {
                int v = Math.Clamp((int)Math.Round(CutVertical ? p.X : p.Y), 0, CutAxisSize);
                int s = CutVertical ? _cutStart.Left : _cutStart.Top, en = CutVertical ? _cutStart.Right : _cutStart.Bottom;
                if (_cutEdge == 0) s = v; else en = v;
                int lo = Math.Min(s, en), hi = Math.Max(Math.Max(s, en), Math.Min(s, en) + 1);
                _cutRect = WithCutRange(_cutStart, lo, Math.Min(hi, CutAxisSize));
                break;
            }
            case Drag.CutMove:
            {
                int delta = (int)Math.Round(CutVertical ? p.X - _dragStart.X : p.Y - _dragStart.Y);
                int s = CutVertical ? _cutStart.Left : _cutStart.Top, len = CutVertical ? _cutStart.Width : _cutStart.Height;
                s = Math.Clamp(s + delta, 0, CutAxisSize - len);
                _cutRect = WithCutRange(_cutStart, s, s + len);
                break;
            }
        }
        _dragLast = p;
        Invalidate();
    }

    /// <summary>Ridimensiona la cornice di ritaglio trascinando la maniglia: i lati toccano un solo asse, e superare il bordo opposto inverte la cornice.</summary>
    private Rectangle ResizeCrop(Rectangle start, int handle, PointF p)
    {
        int x = Math.Clamp((int)Math.Round(p.X), 0, Image.Width), y = Math.Clamp((int)Math.Round(p.Y), 0, Image.Height);
        int l = start.Left, r = start.Right, t = start.Top, b = start.Bottom;
        if (handle is 0 or 6 or 7) l = x;
        if (handle is 2 or 3 or 4) r = x;
        if (handle is 0 or 1 or 2) t = y;
        if (handle is 4 or 5 or 6) b = y;
        var area = Rectangle.FromLTRB(Math.Min(l, r), Math.Min(t, b), Math.Max(l, r), Math.Max(t, b));
        if (area.Width < 1) area.Width = 1;
        if (area.Height < 1) area.Height = 1;
        area.Intersect(FullImage);
        return area;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var drag = _drag;
        _drag = Drag.None;
        switch (drag)
        {
            case Drag.Move or Drag.Handle:
                if (_dragChanged) Commit("", _before!);
                break;
            case Drag.Create:
                Finish(Selection[0], _before!);
                break;
            case Drag.Band:
                SelectItems(Items.Where(item => item.Bounds.IntersectsWith(_band)));
                break;
            case Drag.Crop:
                if (CropArea is { } area && (area.Width < 3 || area.Height < 3)) CropArea = FullImage;
                Invalidate();
                OnStateChanged();
                break;
            case Drag.CropHandle or Drag.CropMove:
                Invalidate();
                OnStateChanged();
                break;
            case Drag.Cut:
                // Un clic o una striscia di 1 px non bastano
                if (CutArea is { } strip && (CutVertical ? strip.Width : strip.Height) < 2) _cutRect = null;
                Invalidate();
                OnStateChanged();
                break;
            case Drag.CutEdge or Drag.CutMove:
                Invalidate();
                OnStateChanged();
                break;
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && _text is { } layer)
        {
            // Doppio clic su una parola: seleziona tutta la riga
            int hit = layer.HitTest(ToImage(e.Location));
            if (hit >= 0)
            {
                layer.SelectLine(hit);
                Invalidate();
            }
            return;
        }
        if (e.Button == MouseButtons.Left && EndPolyline()) return;
        if (e.Button == MouseButtons.Left && ItemAt(ToImage(e.Location)) is TextDrawable text)
        {
            _drag = Drag.None;
            SelectItems([text]);
            BeginTextEdit(text, null);
        }
    }

    private void UpdateCursor(Point client, PointF p)
    {
        if (PendingButtons() is { } buttons && (buttons.Confirm.Contains(client) || buttons.Cancel.Contains(client)))
        {
            Cursor = Cursors.Hand;
            return;
        }
        if (Tool == ToolKind.Crop)
        {
            int ch = CropHandleAt(client);
            Cursor = ch >= 0
                ? (ch is 0 or 4 ? Cursors.SizeNWSE : ch is 2 or 6 ? Cursors.SizeNESW : ch is 1 or 5 ? Cursors.SizeNS : Cursors.SizeWE)
                : CropArea is { } ca && ca.Contains(Point.Round(p)) ? Cursors.SizeAll : Cursors.Cross;
            return;
        }
        if (Tool == ToolKind.CutOut)
        {
            Cursor = CutEdgeAt(client) >= 0 ? (CutVertical ? Cursors.SizeWE : Cursors.SizeNS)
                : CutArea is { } strip && strip.Contains(Point.Round(p)) ? Cursors.SizeAll : Cursors.Cross;
            return;
        }
        int handle = HandleAt(client);
        if (handle >= 0)
        {
            Cursor = Selection[0] is LineDrawable or PolylineDrawable || Selection[0].AccentHandle(handle) ? Cursors.Hand
                : handle is 0 or 4 ? Cursors.SizeNWSE
                : handle is 2 or 6 ? Cursors.SizeNESW
                : handle is 1 or 5 ? Cursors.SizeNS
                : Cursors.SizeWE;
            return;
        }
        var hit = ItemAt(p);
        if (hit is not null && (Tool == ToolKind.Select || Selection.Contains(hit))) Cursor = Cursors.SizeAll;
        else Cursor = Tool == ToolKind.Select ? Cursors.Default : Cursors.Cross;
    }

    // ---- modifica del testo ----------------------------------------------------------------

    /// <summary>Apre una casella di testo sopra l'oggetto. Invio o Esc chiudono, Shift+Invio va a capo.</summary>
    private void BeginTextEdit(TextDrawable item, EditorState? before)
    {
        CommitText();
        _textItem = item;
        // Testo appena creato: ✓ e ✗ già mentre si scrive
        if (before is not null) _pending = [item];
        _textBefore = before ?? Snapshot();
        item.ShowText = false;

        var area = item.TextArea;
        var fill = item.Style.Fill.A == 255 ? item.Style.Fill : item.Style.Line.GetBrightness() > 0.6f ? Color.FromArgb(48, 48, 48) : Color.White;
        int height = (int)Math.Ceiling(Math.Max(item.Style.FontPixels * _zoom * 1.4f, area.Height * _zoom));
        var box = new TextBox
        {
            // Maiusc+Invio va a capo; Invio da solo chiude (vedi sotto)
            AcceptsReturn = true,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            FontFamily = new Avalonia.Media.FontFamily(Fonts.Resolve(item.Style.FontName)),
            FontSize = Math.Max(1, item.Style.FontPixels * _zoom / Scaling),
            FontWeight = item.Style.Bold ? Avalonia.Media.FontWeight.Bold : Avalonia.Media.FontWeight.Normal,
            FontStyle = item.Style.Italic ? Avalonia.Media.FontStyle.Italic : Avalonia.Media.FontStyle.Normal,
            Text = item.Text,
            Padding = default,
            BorderThickness = default,
            CornerRadius = default,
            MinHeight = 0,
            MinWidth = 0,
            VerticalContentAlignment = item.Style.VAlign switch
            {
                StringAlignment.Center => Avalonia.Layout.VerticalAlignment.Center,
                StringAlignment.Far => Avalonia.Layout.VerticalAlignment.Bottom,
                _ => Avalonia.Layout.VerticalAlignment.Top,
            },
            TextAlignment = item.Style.HAlign switch
            {
                StringAlignment.Center => Avalonia.Media.TextAlignment.Center,
                StringAlignment.Far => Avalonia.Media.TextAlignment.Right,
                _ => Avalonia.Media.TextAlignment.Left,
            },
        };
        // I colori sono quelli dell'oggetto in ogni stato, non quelli del tema
        var ink = AppTheme.Brush(Color.FromArgb(255, item.Style.Line));
        foreach (string state in (string[])["", "PointerOver", "Focused"])
        {
            box.Resources["TextControlForeground" + state] = ink;
            box.Resources["TextControlBackground" + state] = AppTheme.Brush(fill);
        }
        box.CaretBrush = ink;
        _textBox = box;
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape || (e.Key is Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
            {
                e.Handled = true;
                CommitText();
                Focus();
            }
        }, RoutingStrategies.Tunnel);
        box.LostFocus += (_, _) => CommitText();
        AddChild(box, Rectangle.Round(new RectangleF(area.X * _zoom, area.Y * _zoom, Math.Max(40, area.Width * _zoom), height)));
        box.Focus();
        box.SelectAll();
        Invalidate();
        OnStateChanged();
    }

    public void CommitText()
    {
        if (_textBox is not { } box || _textItem is not { } item) return;
        _textBox = null;
        _textItem = null;
        string text = (box.Text ?? "").Replace("\r\n", "\n").TrimEnd();
        RemoveChild(box);

        item.ShowText = true;
        bool changed = item.Text != text || !_textBefore!.Items.Any(i => i is TextDrawable t && t.Text == item.Text && t.Bounds == item.Bounds);
        item.Text = text;
        if (text.Length == 0)
        {
            Items.Remove(item);
            Selection.Remove(item);
        }
        else
        {
            using var g = Graphics.FromImage(Measuring);
            item.GrowToFit(g);
        }
        if (changed && (text.Length > 0 || _textBefore!.Items.Count != Items.Count)) Commit("", _textBefore!);
        else
        {
            Invalidate();
            OnStateChanged();
        }
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var images = _history.Images().Append(Image).Concat(_ownedImages).Distinct().ToList();
        images.ForEach(image => image.Dispose());
            _composite?.Dispose();
        _checker.Dispose();
    }
}
