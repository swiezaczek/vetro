using System;
using System.Globalization;
using System.Threading;

namespace Launcher.Core
{
    /// <summary>
    /// Runs Control center choice-card reads and choices off the main loop. One worker runs at a time:
    /// a background live refresh is skipped while busy, while a user choice (OK) or fresh open that arrives
    /// mid-refresh is queued so it is never dropped and a stale pre-switch read cannot clear "Switching…".
    /// Pure (no EFL or native shell P/Invoke), so concurrency and queuing are unit-tested on a desktop.
    /// </summary>
    internal sealed class ChoiceWorker
    {
        private readonly object _gate = new object();
        private readonly string _name;
        private readonly Func<bool, ChoiceState> _read;
        private readonly Func<int, string> _setCommand;
        private readonly Func<string, string> _runShell;
        private readonly Func<ChoiceRow, ChoiceState> _choose;
        private readonly Action<string> _log;
        private bool _busy;
        private bool _choosing;
        private ChoiceRow _pendingChoice;
        private bool _pendingFresh;
        private bool _pendingRefresh;
        private ChoiceState _ready;
        private bool _readyFromRefresh;
        private ChoiceState _lastState;

        public ChoiceWorker(string name, Func<bool, ChoiceState> read, Func<int, string> setCommand, Func<string, string> runShell, Action<string> log)
        {
            _name = name; _read = read; _setCommand = setCommand; _runShell = runShell; _log = log;
        }

        public ChoiceWorker(string name, Func<bool, ChoiceState> read, Func<ChoiceRow, ChoiceState> choose, Action<string> log)
        {
            _name = name; _read = read; _choose = choose; _log = log;
        }

        public string Name { get { return _name; } }

        public bool Busy { get { lock (_gate) return _busy; } }

        /// <summary>
        /// Reads in the background (after choosing <paramref name="row"/> first, when it is given).
        /// A user choice that arrives during an in-flight background read is queued and returns true;
        /// a second choice while one is already under way returns false.
        /// </summary>
        public bool Request(ChoiceRow row = null)
        {
            lock (_gate)
            {
                if (row != null)
                {
                    if (_choosing) return false;
                    _choosing = true;
                    _ready = null;   // any unconsumed background read is stale and must not clear "Switching…" early
                    _pendingRefresh = false;
                    if (_busy)
                    {
                        _pendingChoice = row;
                        _pendingFresh = false;
                        return true;
                    }
                    _busy = true;
                    StartThread(row, false);
                    return true;
                }
                _ready = null;
                _pendingRefresh = false;
                if (_busy)
                {
                    if (_pendingChoice == null) _pendingFresh = true;
                    return true;
                }
                _busy = true;
                StartThread(null, false);
                return true;
            }
        }

        /// <summary>
        /// Starts a quiet background refresh. When <paramref name="queueIfBusy"/> is true (a remote shortcut key arrived
        /// while a background refresh is already in flight), coalesces at most one follow-up refresh instead of dropping it.
        /// Never overwrites an unconsumed non-refresh result waiting in <c>_ready</c>.
        /// </summary>
        public bool RequestRefresh(bool queueIfBusy = false)
        {
            lock (_gate)
            {
                if (_busy)
                {
                    if (!queueIfBusy || _choosing || _pendingFresh) return false;
                    _pendingRefresh = true;
                    return true;
                }
                if (_ready != null && (!queueIfBusy || !_readyFromRefresh)) return false;
                _busy = true;
                StartThread(null, true);
                return true;
            }
        }

        /// <summary>Drops any queued follow-up refresh (Control center closed).</summary>
        public void CancelPendingRefresh()
        {
            lock (_gate) _pendingRefresh = false;
        }

        public ChoiceState TryTake()
        {
            bool unused;
            return TryTake(out unused);
        }

        public ChoiceState TryTake(out bool fromRefresh)
        {
            lock (_gate)
            {
                ChoiceState s = _ready;
                fromRefresh = _readyFromRefresh;
                _ready = null;
                return s;
            }
        }

        private void StartThread(ChoiceRow initialRow, bool initialRefresh)
        {
            var t = new Thread(() =>
            {
                ChoiceRow row = initialRow;
                bool refresh = initialRefresh;
                while (true)
                {
                    ChoiceState st = null;
                    try
                    {
                        long r0 = DateTime.UtcNow.Ticks;
                        if (row != null && _choose != null)
                        {
                            st = _choose(row);
                            string note = st == null ? "" : (st.Note ?? "");
                            int count = st == null || st.Rows == null ? 0 : st.Rows.Count;
                            _log(_name + ": chose " + (row.Id ?? row.Value.ToString(CultureInfo.InvariantCulture)) + ", " +
                                (st == null ? "no answer" : count + " rows" + (note.Length > 0 ? " (" + note + ")" : "")) +
                                " in " + (DateTime.UtcNow.Ticks - r0) / 10000 + " ms");
                        }
                        else
                        {
                            if (row != null && _setCommand != null)
                            {
                                string cmd = _setCommand(row.Value);
                                if (cmd != null)
                                {
                                    long t0 = DateTime.UtcNow.Ticks;
                                    string answer = (_runShell(cmd) ?? "").Trim();
                                    _log(_name + ": set " + row.Value + " answered \"" + answer + "\" in " + (DateTime.UtcNow.Ticks - t0) / 10000 + " ms");
                                }
                            }
                            r0 = DateTime.UtcNow.Ticks;
                            st = _read(!refresh) ?? new ChoiceState { Note = "Not available", Choosable = false };
                            bool changed = _lastState == null || !st.SameAs(_lastState);
                            if (!refresh || changed)
                            {
                                string note = st.Note ?? "";
                                int count = st.Rows == null ? 0 : st.Rows.Count;
                                _log(_name + ": " + (refresh ? "updated " : "read ") + count + " rows" +
                                    (note.Length > 0 ? " (" + note + ")" : "") + " in " + (DateTime.UtcNow.Ticks - r0) / 10000 + " ms");
                            }
                        }
                    }
                    catch (Exception ex) { _log(_name + ": " + ex.Message); }

                    st = st ?? new ChoiceState { Note = "Not available", Choosable = false };
                    _lastState = st;

                    lock (_gate)
                    {
                        if (_pendingChoice != null)
                        {
                            row = _pendingChoice;
                            _pendingChoice = null;
                            _pendingFresh = false;
                            _pendingRefresh = false;
                            refresh = false;
                            continue;
                        }
                        if (_pendingFresh)
                        {
                            _pendingFresh = false;
                            _pendingRefresh = false;
                            row = null;
                            refresh = false;
                            _choosing = false;
                            continue;
                        }
                        if (_pendingRefresh)
                        {
                            _ready = st;
                            _readyFromRefresh = true;
                            _pendingRefresh = false;
                            row = null;
                            refresh = true;
                            _choosing = false;
                            continue;
                        }
                        _ready = st;
                        _readyFromRefresh = refresh;
                        _busy = false;
                        _choosing = false;
                        break;
                    }
                }
            });
            t.IsBackground = true;
            t.Name = _name;
            t.Start();
        }
    }
}
