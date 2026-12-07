using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class UndoStackTests
{
    /// <summary>Applies "value = to" and records it, returning the undo action.</summary>
    private static void Set(UndoStack stack, int[] box, int to)
    {
        int from = box[0];
        box[0] = to;
        stack.Push(new DelegateUndoAction($"set {to}", () => box[0] = from, () => box[0] = to));
    }

    [Fact]
    public void Undo_and_redo_walk_history()
    {
        var stack = new UndoStack();
        int[] box = [0];
        Set(stack, box, 1);
        Set(stack, box, 2);

        Assert.True(stack.Undo());
        Assert.Equal(1, box[0]);
        Assert.Equal("set 2", stack.RedoDescription);
        Assert.True(stack.Undo());
        Assert.Equal(0, box[0]);
        Assert.False(stack.Undo());

        Assert.True(stack.Redo());
        Assert.True(stack.Redo());
        Assert.Equal(2, box[0]);
        Assert.False(stack.Redo());
    }

    [Fact]
    public void New_action_clears_redo()
    {
        var stack = new UndoStack();
        int[] box = [0];
        Set(stack, box, 1);
        stack.Undo();
        Set(stack, box, 5);
        Assert.False(stack.CanRedo);
        Assert.Equal("set 5", stack.UndoDescription);
    }

    [Fact]
    public void Limit_drops_oldest_actions()
    {
        var stack = new UndoStack(limit: 3);
        int[] box = [0];
        for (int i = 1; i <= 5; i++) Set(stack, box, i);

        Assert.Equal(3, stack.UndoCount);
        while (stack.Undo()) { }
        Assert.Equal(2, box[0]);
    }

    [Fact]
    public void Saved_marker_tracks_undo_back_to_saved_state()
    {
        var stack = new UndoStack();
        int[] box = [0];
        Assert.True(stack.IsAtSavedState);

        Set(stack, box, 1);
        Assert.False(stack.IsAtSavedState);
        stack.MarkSaved();
        Assert.True(stack.IsAtSavedState);

        Set(stack, box, 2);
        Assert.False(stack.IsAtSavedState);
        stack.Undo();
        Assert.True(stack.IsAtSavedState);
        stack.Undo();
        Assert.False(stack.IsAtSavedState);
        stack.Redo();
        Assert.True(stack.IsAtSavedState);
    }

    [Fact]
    public void Saved_state_discarded_from_redo_is_never_saved_again()
    {
        var stack = new UndoStack();
        int[] box = [0];
        Set(stack, box, 1);
        stack.MarkSaved();
        stack.Undo();
        Set(stack, box, 1); // same value, but a different edit history
        Assert.False(stack.IsAtSavedState);
        stack.Undo();
        Assert.False(stack.IsAtSavedState);
    }

    [Fact]
    public void Saved_state_trimmed_by_limit_is_not_reported()
    {
        var stack = new UndoStack(limit: 2);
        int[] box = [0];
        Assert.True(stack.IsAtSavedState);
        Set(stack, box, 1);
        Set(stack, box, 2);
        Set(stack, box, 3);
        while (stack.Undo()) { }
        Assert.Equal(1, box[0]);
        Assert.False(stack.IsAtSavedState);
    }

    [Fact]
    public void Clear_forgets_history_and_marks_saved()
    {
        var stack = new UndoStack();
        int[] box = [0];
        Set(stack, box, 1);
        stack.Clear();
        Assert.False(stack.CanUndo);
        Assert.True(stack.IsAtSavedState);
    }

    [Fact]
    public void Snapshot_restores_headers_and_cells()
    {
        var doc = CsvDocument.FromText("a,b\n1,2\n3,4");
        var snapshot = DocumentSnapshot.Capture(doc);

        doc.InsertColumn(1, "x");
        doc.Rows[0][0] = "changed";
        doc.RemoveRow(1);

        snapshot.Restore(doc);
        Assert.Equal(["a", "b"], doc.Headers);
        Assert.Equal(2, doc.RowCount);
        Assert.Equal(["1", "2"], doc.Rows[0]);
        Assert.Equal(["3", "4"], doc.Rows[1]);
    }

    [Fact]
    public void GridViewState_clone_is_independent()
    {
        var state = new GridViewState { Sort = new SortSpec(1, SortDirection.Ascending) };
        state.SetFilter(0, ["a"]);
        var copy = state.Clone();
        state.ClearFilters();
        state.Sort = null;

        Assert.True(copy.IsFiltered(0));
        Assert.NotNull(copy.Sort);
        state.CopyFrom(copy);
        Assert.True(state.IsFiltered(0));
    }
}
