namespace ScreenShootEight.Editor;

/// <summary>Lo stato dell'editor in un certo momento: copie degli oggetti, selezione e (solo se è cambiata) l'immagine.</summary>
internal sealed record EditorState(List<Drawable> Items, int[] Selection, Bitmap Image);

/// <summary>Un passo annullabile: lo stato prima e dopo. <see cref="Key"/> unisce i passi consecutivi dello stesso tipo.</summary>
internal sealed class Edit(string key, EditorState before, EditorState after)
{
    public string Key { get; } = key;
    public EditorState Before { get; } = before;
    public EditorState After { get; set; } = after;
    public bool ChangesImage => !ReferenceEquals(Before.Image, After.Image);
}

/// <summary>
/// Undo e redo con due pile. Gli oggetti sono pochi e leggeri, quindi ogni passo tiene una copia dell'elenco;
/// le bitmap sono tenute solo dai passi che cambiano l'immagine, fino a un limite di memoria.
/// </summary>
internal sealed class UndoStack(long maxImageBytes = 256L * 1024 * 1024)
{
    private readonly List<Edit> _undo = [];
    private readonly List<Edit> _redo = [];

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int Count => _undo.Count;

    /// <summary>Aggiunge un passo; se ha la stessa chiave dell'ultimo (e la chiave non è vuota) lo unisce a quello.</summary>
    public void Push(Edit edit, Bitmap current)
    {
        ClearRedo(current);
        if (edit.Key.Length > 0 && _undo.Count > 0 && _undo[^1].Key == edit.Key && !edit.ChangesImage && !_undo[^1].ChangesImage)
        {
            _undo[^1].After = edit.After;
            return;
        }
        _undo.Add(edit);
        Trim(current);
    }

    /// <summary>Chiude l'unione: il prossimo passo sarà separato anche se ha la stessa chiave.</summary>
    public void Seal()
    {
        if (_undo.Count > 0 && _undo[^1].Key.Length > 0) _undo[^1] = new Edit("", _undo[^1].Before, _undo[^1].After);
    }

    public EditorState? Undo()
    {
        if (_undo.Count == 0) return null;
        var edit = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(edit);
        return edit.Before;
    }

    public EditorState? Redo()
    {
        if (_redo.Count == 0) return null;
        var edit = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(edit);
        return edit.After;
    }

    private void ClearRedo(Bitmap current)
    {
        // Le immagini "dopo" dei passi annullati non servono più a nessuno
        foreach (var edit in _redo)
        {
            if (edit.ChangesImage && !ReferenceEquals(edit.After.Image, current)) edit.After.Image.Dispose();
        }
        _redo.Clear();
    }

    private void Trim(Bitmap current)
    {
        long bytes = _undo.Where(e => e.ChangesImage).Sum(e => 4L * e.Before.Image.Width * e.Before.Image.Height);
        while (bytes > maxImageBytes && _undo.Count > 1)
        {
            var oldest = _undo[0];
            _undo.RemoveAt(0);
            if (!oldest.ChangesImage) continue;
            bytes -= 4L * oldest.Before.Image.Width * oldest.Before.Image.Height;
            if (!ReferenceEquals(oldest.Before.Image, current)) oldest.Before.Image.Dispose();
        }
    }

    /// <summary>Tutte le bitmap tenute dalla cronologia, per liberarle alla chiusura dell'editor.</summary>
    public IEnumerable<Bitmap> Images() =>
        _undo.Concat(_redo).SelectMany(e => new[] { e.Before.Image, e.After.Image }).Distinct();
}
