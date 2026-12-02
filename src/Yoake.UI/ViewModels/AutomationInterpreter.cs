using Yoake.Core.Automation;

namespace Yoake.UI.ViewModels;

// Items, runs and export/validation leases are owned by the UI dispatcher.
// Native destruction is always done on a worker once the last lease ends.
internal sealed class AutomationInterpreter(IAutomationScript script, Action<IAutomationScript> dispose)
{
    private int _users;
    private bool _retired;
    public IAutomationScript Script { get; } = script;

    public Lease Acquire()
    {
        if (_retired) throw new InvalidOperationException("The Automation interpreter has been retired.");
        _users++;
        return new(this);
    }

    public void Retire()
    {
        if (_retired) return;
        _retired = true;
        if (_users == 0) dispose(Script);
    }

    internal sealed class Lease(AutomationInterpreter owner) : IDisposable
    {
        private AutomationInterpreter? _owner = owner;
        public void Dispose()
        {
            if (_owner is not { } current) return;
            _owner = null;
            if (--current._users == 0 && current._retired) current.DisposeRetired();
        }
    }

    private void DisposeRetired() => dispose(Script);
}
