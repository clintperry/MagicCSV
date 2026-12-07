namespace MagicCSV.Core;

/// <summary>A change that can be reversed and re-applied.</summary>
public interface IUndoAction
{
    /// <summary>Short text for menus, e.g. "Fill" or "Delete Row".</summary>
    string Description { get; }
    void Undo();
    void Redo();
}

/// <summary>An undo action built from two delegates.</summary>
public sealed class DelegateUndoAction(string description, Action undo, Action redo) : IUndoAction
{
    public string Description { get; } = description;
    public void Undo() => undo();
    public void Redo() => redo();
}

/// <summary>
/// Linear undo/redo history with a size limit and a "saved" marker, so the editor can tell
/// whether undoing has brought the document back to its last saved state.
/// </summary>
public sealed class UndoStack
{
    // Every state of the document gets a unique id: the id of the action that produced it,
    // or _baseId for the oldest state still reachable. Ids are never reused.
    private readonly LinkedList<(IUndoAction Action, long Id)> _undo = new();
    private readonly Stack<(IUndoAction Action, long Id)> _redo = new();
    private long _nextId = 1;
    private long _baseId;
    private long _savedId;

    public UndoStack(int limit = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        Limit = limit;
    }

    public int Limit { get; }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;
    public string? UndoDescription => _undo.Last?.Value.Action.Description;
    public string? RedoDescription => _redo.TryPeek(out var a) ? a.Action.Description : null;

    private long CurrentId => _undo.Last?.Value.Id ?? _baseId;

    /// <summary>True when the current state matches the last <see cref="MarkSaved"/> call.</summary>
    public bool IsAtSavedState => CurrentId == _savedId;

    /// <summary>Raised after any push, undo, redo, save mark or clear.</summary>
    public event EventHandler? Changed;

    /// <summary>Records an action that has already been applied. Clears the redo history.</summary>
    public void Push(IUndoAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _redo.Clear();
        _undo.AddLast((action, _nextId++));
        if (_undo.Count > Limit)
        {
            _baseId = _undo.First!.Value.Id;
            _undo.RemoveFirst();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool Undo()
    {
        if (_undo.Last is not { } node) return false;
        _undo.RemoveLast();
        node.Value.Action.Undo();
        _redo.Push(node.Value);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        if (!_redo.TryPop(out var entry)) return false;
        entry.Action.Redo();
        _undo.AddLast(entry);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Remembers the current state as the saved one.</summary>
    public void MarkSaved()
    {
        _savedId = CurrentId;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Forgets all history (e.g. when a file is opened); the current state counts as saved.</summary>
    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        _baseId = _savedId = _nextId++;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>A full copy of a document's headers and cells, for undoing structural changes.</summary>
public sealed class DocumentSnapshot
{
    private readonly string[] _headers;
    private readonly string[][] _rows;

    private DocumentSnapshot(string[] headers, string[][] rows)
    {
        _headers = headers;
        _rows = rows;
    }

    public int ColumnCount => _headers.Length;
    public int RowCount => _rows.Length;

    public static DocumentSnapshot Capture(CsvDocument document) =>
        new([.. document.Headers], [.. document.Rows.Select(r => r.ToArray())]);

    /// <summary>Puts the document back to this snapshot. Row lists are replaced with new instances.</summary>
    public void Restore(CsvDocument document)
    {
        document.Headers.Clear();
        document.Headers.AddRange(_headers);
        document.Rows.Clear();
        foreach (var row in _rows)
            document.Rows.Add([.. row]);
    }
}
