using System;
using Launcher.Core;
using Launcher.Native;

namespace Launcher.Ui
{
    /// <summary>
    /// Reads (and sets) one Control center choice card off the main loop: a busctl, vconftool or curl call can take a moment, and the dock
    /// must keep drawing. Delegates queuing and concurrency to <see cref="ChoiceWorker"/> using <see cref="Shell.Read"/>.
    /// </summary>
    internal sealed class ChoiceSource
    {
        private readonly ChoiceWorker _worker;

        /// <param name="read">The read, on the worker thread; receives <c>true</c> for a fresh read and <c>false</c> for a live refresh.</param>
        /// <param name="setCommand">The command that sets a row's value (null for a value that cannot be set).</param>
        public ChoiceSource(string name, Func<bool, ChoiceState> read, Func<int, string> setCommand, Action<string> log)
        {
            _worker = new ChoiceWorker(name, read, setCommand, Shell.Read, log);
        }

        /// <param name="read">The read, on the worker thread.</param>
        /// <param name="setCommand">The command that sets a row's value (null for a value that cannot be set).</param>
        public ChoiceSource(string name, Func<ChoiceState> read, Func<int, string> setCommand, Action<string> log)
            : this(name, _ => read(), setCommand, log) { }

        /// <param name="choose">A choice that answers the card's new state itself (a Shard card: the service reads the Shard again), on the worker thread.</param>
        public ChoiceSource(string name, Func<ChoiceState> read, Func<ChoiceRow, ChoiceState> choose, Action<string> log)
        {
            _worker = new ChoiceWorker(name, _ => read(), choose, log);
        }

        public string Name { get { return _worker.Name; } }

        public bool Busy { get { return _worker.Busy; } }

        public bool Request(ChoiceRow row = null) { return _worker.Request(row); }

        public bool RequestRefresh(bool queueIfBusy = false) { return _worker.RequestRefresh(queueIfBusy); }

        public void CancelPendingRefresh() { _worker.CancelPendingRefresh(); }

        public ChoiceState TryTake() { return _worker.TryTake(); }

        public ChoiceState TryTake(out bool fromRefresh) { return _worker.TryTake(out fromRefresh); }
    }
}
