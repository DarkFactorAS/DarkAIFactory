import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from "react";
import { apiFetch } from "./auth.jsx";
import { POLL_INTERVAL_MS } from "./agentApi.js";

const ACK_KEY = "aidashboard.shutdownAcknowledged";
const URL = "/api/system/shutdown";
const RESUME_URL = "/api/system/resume";

// The agent host does not yet implement pause/resume: it only handles the legacy shutdown request
// and never reports a `Paused` state, and resuming cannot restart agents that have exited. Keep the
// pause UI disabled until the agent-side implementation ships, otherwise the backend's
// "empty live-instance list => agentsPaused" fallback would show "Paused" for exited agents.
const PAUSE_RESUME_SUPPORTED = false;

// An active pause has a pause record that has not been resumed yet.
const isPaused = (pause) => PAUSE_RESUME_SUPPORTED && !!pause && !pause.resumedAt;

const ShutdownContext = createContext({
  shutdown: null,
  pause: null,
  paused: false,
  agentsPaused: false,
  requestShutdown: async () => {},
  resume: async () => {},
});

export function ShutdownProvider({ children }) {
  const [state, setState] = useState({ shutdown: null, pause: null, agentsPaused: false });

  const stateRef = useRef(state);
  stateRef.current = state;

  // Monotonic request counter: only the most recently started GET may update
  // state, so a slow poll that resolves late cannot overwrite newer data.
  const latestRequest = useRef(0);
  const inFlight = useRef(false);

  const refresh = useCallback(async () => {
    const requestId = ++latestRequest.current;
    inFlight.current = true;
    try {
      const response = await apiFetch(URL);
      if (requestId !== latestRequest.current || !response.ok) return;
      const body = await response.json();
      if (requestId !== latestRequest.current) return;
      setState({ shutdown: body?.shutdown ?? null, pause: body?.pause ?? null, agentsPaused: !!body?.agentsPaused });
    } catch {
      // keep the last known state
    } finally {
      if (requestId === latestRequest.current) inFlight.current = false;
    }
  }, []);

  useEffect(() => {
    refresh();
    // Skip a poll tick while the previous request is still running so slow
    // responses do not pile up (explicit refreshes still supersede them).
    const timer = setInterval(() => {
      if (!inFlight.current) refresh();
    }, POLL_INTERVAL_MS);
    return () => clearInterval(timer);
  }, [refresh]);

  const requestShutdown = useCallback(async () => {
    const response = await apiFetch(URL, { method: "POST" });
    if (!response.ok) {
      let message = "Unable to request a shutdown.";
      try {
        const body = await response.json();
        if (body?.error) message = body.error;
      } catch {
        // keep fallback
      }
      throw new Error(message);
    }
    await refresh();
  }, [refresh]);

  const resume = useCallback(async () => {
    const response = await apiFetch(RESUME_URL, { method: "POST" });
    if (!response.ok) {
      let message = "Unable to resume the agents.";
      try {
        const body = await response.json();
        if (body?.error) message = body.error;
      } catch {
        // keep fallback
      }
      throw new Error(message);
    }
    // The backend closes the pending shutdown as `restarted` on resume. Acknowledge it up front so
    // the "system has been restarted" dialog is not shown for a plain Resume.
    const pending = stateRef.current.shutdown;
    if (pending?.id != null) writeAcknowledged(pending.id);
    await refresh();
  }, [refresh]);

  const value = useMemo(
    () => ({
      ...state,
      agentsPaused: PAUSE_RESUME_SUPPORTED && state.agentsPaused,
      paused: isPaused(state.pause),
      requestShutdown,
      resume,
    }),
    [state, requestShutdown, resume],
  );
  return <ShutdownContext.Provider value={value}>{children}</ShutdownContext.Provider>;
}

export const useShutdown = () => useContext(ShutdownContext);

function readAcknowledged() {
  try {
    return window.localStorage.getItem(ACK_KEY);
  } catch {
    return null;
  }
}

function writeAcknowledged(id) {
  try {
    window.localStorage.setItem(ACK_KEY, String(id));
  } catch {
    // ignore storage errors
  }
}

export function ShutdownStatus() {
  const { shutdown, paused, agentsPaused } = useShutdown();
  const [dismissedId, setDismissedId] = useState(null);

  if (paused) {
    return (
      <div
        role="status"
        data-testid="shutdown-banner"
        className="fixed inset-x-0 top-0 z-[60] bg-amber-500 px-4 py-2 text-center text-sm font-semibold text-slate-900 shadow dark:bg-amber-600 dark:text-white"
      >
        {agentsPaused ? "Paused" : "Draining…"}
      </div>
    );
  }

  if (shutdown?.state === "restarted") {
    const id = String(shutdown.id);
    if (dismissedId === id || readAcknowledged() === id) return null;
    return (
      <RestartedDialog
        onDismiss={() => {
          writeAcknowledged(id);
          setDismissedId(id);
        }}
      />
    );
  }
  return null;
}

// Modal shown after a restart. Moves focus into the dialog, keeps Tab inside it, dismisses on
// Escape and restores focus to the previously focused element when it closes.
function RestartedDialog({ onDismiss }) {
  // Keep the latest onDismiss in a ref so the key listener is registered only once.
  const onDismissRef = useRef(onDismiss);
  onDismissRef.current = onDismiss;
  const dialogRef = useRef(null);
  useEffect(() => {
    const dialog = dialogRef.current;
    const previouslyFocused = document.activeElement;
    dialog?.focus();
    const focusable = () => Array.from(dialog?.querySelectorAll(
      'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])') ?? []);
    const onKey = (e) => {
      if (e.key === "Escape") { onDismissRef.current(); return; }
      if (e.key !== "Tab" || !dialog) return;
      const items = focusable();
      if (items.length === 0) { e.preventDefault(); dialog.focus(); return; }
      const first = items[0];
      const last = items[items.length - 1];
      const active = document.activeElement;
      if (!dialog.contains(active) || active === dialog) {
        e.preventDefault();
        (e.shiftKey ? last : first).focus();
      } else if (e.shiftKey && active === first) {
        e.preventDefault();
        last.focus();
      } else if (!e.shiftKey && active === last) {
        e.preventDefault();
        first.focus();
      }
    };
    window.addEventListener("keydown", onKey);
    return () => {
      window.removeEventListener("keydown", onKey);
      if (previouslyFocused instanceof HTMLElement) previouslyFocused.focus();
    };
  }, []);

  return (
    <div className="fixed inset-0 z-[70] flex items-center justify-center bg-black/50 p-4">
      <div
        ref={dialogRef}
        tabIndex={-1}
        role="dialog"
        aria-modal="true"
        aria-label="System restarted"
        data-testid="restarted-dialog"
        className="w-full max-w-md rounded border border-slate-200 bg-white p-4 text-sm text-slate-900 shadow-lg focus:outline-none dark:border-slate-600 dark:bg-slate-800 dark:text-white"
      >
        <p>The system has been restarted.</p>
        <div className="mt-4 flex justify-end">
          <button
            type="button"
            onClick={onDismiss}
            className="rounded bg-sky-600 px-3 py-1 text-white hover:bg-sky-700 focus:outline-none focus:ring-2 focus:ring-sky-400"
          >
            OK
          </button>
        </div>
      </div>
    </div>
  );
}
