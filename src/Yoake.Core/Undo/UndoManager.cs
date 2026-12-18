namespace Yoake.Core.Undo;

public interface IUndoOperation
{
    string Name { get; }
    void Undo();
    void Redo();
}

public interface IMergeableUndoOperation : IUndoOperation
{
    // Called only inside a transaction, after the next operation has executed.
    bool TryMerge(IUndoOperation next);
}

public interface IUndoTransaction : IDisposable
{
    bool IsCompleted { get; }
    void Commit();
    void Cancel();
}

public sealed class DelegateUndoOperation(string name, Action undo, Action redo) : IUndoOperation
{
    public string Name { get; } = string.IsNullOrWhiteSpace(name) ? "Edit" : name;
    public void Undo() => undo();
    public void Redo() => redo();
}

public sealed class UndoManager
{
    private readonly Stack<HistoryItem> _undo = new();
    private readonly Stack<HistoryItem> _redo = new();
    private UndoTransaction? _transaction;

    private sealed record HistoryItem(IUndoOperation Operation, long Before, long After, object? BeforeContext, object? AfterContext);
    // Optional document-owner metadata. Core operations never depend on UI types.
    public Func<object?>? CaptureContext { get; set; }
    public object? RestoredContext { get; private set; }
    public long HistoryRevision => _state;
    public void RefreshLatestContext(long previousRevision)
    {
        if (_state == previousRevision || _redo.Count != 0 || !_undo.TryPeek(out var item) || item.After != _state || CaptureContext is null) return;
        var context = CaptureContext();
        _undo.Pop(); _undo.Push(item with { AfterContext = context });
    }
    private long _state, _nextState, _savedState;
    private int _historyLimit;
    public bool IsDirty => _state != _savedState;
    public bool IsTransactionActive => _transaction is not null;
    public void MarkSaved() { _savedState = _state; Changed?.Invoke(this, EventArgs.Empty); }
    public event EventHandler? Changed;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? NextUndoName => _undo.TryPeek(out var item) ? item.Operation.Name : null;
    public string? NextRedoName => _redo.TryPeek(out var item) ? item.Operation.Name : null;

    public void SetHistoryLimit(int limit)
    {
        if (limit < 0) throw new ArgumentOutOfRangeException(nameof(limit));
        _historyLimit = limit;
        Trim(_undo); Trim(_redo);
    }

    private void Trim(Stack<HistoryItem> history)
    {
        if (_historyLimit == 0 || history.Count <= _historyLimit) return;
        var retained = history.Take(_historyLimit).Reverse().ToArray();
        history.Clear();
        foreach (var entry in retained) history.Push(entry);
    }

    public IUndoTransaction BeginTransaction(string name)
    {
        if (_transaction is not null)
            throw new InvalidOperationException("Nested undo transactions are not supported.");
        _transaction = new UndoTransaction(this, string.IsNullOrWhiteSpace(name) ? "Edit" : name, CaptureContext?.Invoke());
        return _transaction;
    }

    public void Execute(IUndoOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var before = _transaction is null ? CaptureContext?.Invoke() : null;
        operation.Redo();
        if (_transaction is not null)
        {
            _transaction.Add(operation);
            return;
        }
        PushUndo(operation, before, CaptureContext?.Invoke());
    }

    // Publish a successful Automation run as separate logical checkpoints while
    // retaining atomic rollback and a single history-state notification.
    public void ExecuteBatch(IReadOnlyList<IUndoOperation> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        if (_transaction is not null)
            throw new InvalidOperationException("Cannot publish checkpoints inside a transaction.");
        var completed = 0;
        var contexts = new (object? Before, object? After)[operations.Count];
        try
        {
            for (; completed < operations.Count;)
            {
                var before = CaptureContext?.Invoke();
                operations[completed].Redo();
                completed++;
                contexts[completed-1] = (before, CaptureContext?.Invoke());
            }
        }
        catch
        {
            for (var i = completed - 1; i >= 0; i--) operations[i].Undo();
            throw;
        }
        for (var i=0;i<operations.Count;i++) PushUndo(operations[i], contexts[i].Before, contexts[i].After, notify: false);
        if (operations.Count > 0) Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool Undo()
    {
        if (_transaction is not null)
            throw new InvalidOperationException("Cannot undo while a transaction is active.");
        RestoredContext = null;
        if (!_undo.TryPop(out var operation))
            return false;
        operation.Operation.Undo();
        _state = operation.Before;
        RestoredContext = operation.BeforeContext;
        _redo.Push(operation);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        if (_transaction is not null)
            throw new InvalidOperationException("Cannot redo while a transaction is active.");
        RestoredContext = null;
        if (!_redo.TryPop(out var operation))
            return false;
        operation.Operation.Redo();
        _state = operation.After;
        RestoredContext = operation.AfterContext;
        _undo.Push(operation);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void PushUndo(IUndoOperation operation, object? before, object? after, bool notify = true)
    {
        _undo.Push(new HistoryItem(operation, _state, ++_nextState, before, after));
        Trim(_undo);
        _state = _nextState;
        _redo.Clear();
        if (notify) Changed?.Invoke(this, EventArgs.Empty);
    }

    private void CommitTransaction(UndoTransaction transaction)
    {
        EnsureTransactionOwner(transaction);
        _transaction = null;
        var operation = transaction.Build();
        if (operation is not null)
            PushUndo(operation, transaction.BeforeContext, CaptureContext?.Invoke());
        else
            Changed?.Invoke(this, EventArgs.Empty);
    }

    private void CancelTransaction(UndoTransaction transaction)
    {
        EnsureTransactionOwner(transaction);
        _transaction = null;
        transaction.Rollback();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void EnsureTransactionOwner(UndoTransaction transaction)
    {
        if (!ReferenceEquals(_transaction, transaction))
            throw new InvalidOperationException("Undo transaction ownership mismatch.");
    }

    private sealed class UndoTransaction(UndoManager owner, string name, object? beforeContext) : IUndoTransaction
    {
        private readonly List<IUndoOperation> _operations = [];
        private bool _completed;

        public bool IsCompleted => _completed;
        public object? BeforeContext { get; } = beforeContext;
        public void Add(IUndoOperation operation)
        {
            if (_completed) throw new InvalidOperationException("Undo transaction is already complete.");
            if(_operations.LastOrDefault() is IMergeableUndoOperation previous && previous.TryMerge(operation))return;
            _operations.Add(operation);
        }

        public IUndoOperation? Build() => _operations.Count switch
        {
            0 => null,
            1 => new NamedUndoOperation(name, _operations[0]),
            _ => new CompositeUndoOperation(name, [.. _operations]),
        };

        public void Commit()
        {
            if (_completed) return;
            _completed = true;
            owner.CommitTransaction(this);
        }

        public void Cancel()
        {
            if (_completed) return;
            _completed = true;
            owner.CancelTransaction(this);
        }

        public void Dispose()
        {
            // Visual gestures must opt in to success. Pointer-capture loss, Esc,
            // exceptions, or an early return automatically restore pre-gesture state.
            if (!_completed) Cancel();
        }

        public void Rollback()
        {
            for (var i = _operations.Count - 1; i >= 0; i--)
                _operations[i].Undo();
        }
    }

    private sealed class NamedUndoOperation(string name, IUndoOperation inner) : IUndoOperation
    {
        public string Name { get; } = name;
        public void Undo() => inner.Undo();
        public void Redo() => inner.Redo();
    }

    private sealed class CompositeUndoOperation(string name, IReadOnlyList<IUndoOperation> operations) : IUndoOperation
    {
        public string Name { get; } = name;
        public void Undo()
        {
            for (var i = operations.Count - 1; i >= 0; i--)
                operations[i].Undo();
        }
        public void Redo()
        {
            foreach (var operation in operations)
                operation.Redo();
        }
    }
}
