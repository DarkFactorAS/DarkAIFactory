import { useEffect, useRef, useState } from "react";
import { useAuth } from "./auth.jsx";
import { getStuckTaskMinutes, getWaitingAlertMinutes, saveStuckTaskMinutes, saveTeamName, saveWaitingAlertMinutes } from "./agentApi.js";
import { MAX_TEAM_NAME_LENGTH, useTeamName } from "./useTeamName.jsx";

// Settings overlay: a native <dialog> opened with showModal() (top layer, inert page, focus trap,
// focus returns to the cogwheel on close). Holds the team name and the login/logout controls.
export default function SettingsOverlay({ onClose }) {
  const { username, canEdit, logout, openLogin } = useAuth();
  const { teamName, setTeamName } = useTeamName();
  const ref = useRef(null);
  const inFlight = useRef(false);
  const [value, setValue] = useState(teamName);
  const [error, setError] = useState(null);
  const [saving, setSaving] = useState(false);
  const [minutes, setMinutes] = useState("60");
  const [minutesError, setMinutesError] = useState(null);
  const [minutesSaving, setMinutesSaving] = useState(false);
  const [stuckMinutes, setStuckMinutes] = useState("10");
  const [stuckError, setStuckError] = useState(null);
  const [stuckSaving, setStuckSaving] = useState(false);
  const titleId = "settings-title";
  const syncedTeamName = useRef(teamName);

  // The team name may load after the overlay mounts. Keep the draft in sync with the loaded name
  // unless the user has already edited it, so Save never overwrites the name with a stale draft.
  useEffect(() => {
    const previous = syncedTeamName.current;
    syncedTeamName.current = teamName;
    setValue((current) => (current === previous ? teamName : current));
  }, [teamName]);

  useEffect(() => {
    const dialog = ref.current;
    if (!dialog) return undefined;
    if (!dialog.open) dialog.showModal();
    return () => {
      if (dialog.open) dialog.close();
    };
  }, []);

  useEffect(() => {
    let cancelled = false;
    getWaitingAlertMinutes()
      .then((body) => {
        if (!cancelled && Number.isInteger(body?.waitingAlertMinutes)) setMinutes(String(body.waitingAlertMinutes));
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, []);

  useEffect(() => {
    let cancelled = false;
    getStuckTaskMinutes()
      .then((body) => {
        if (!cancelled && Number.isInteger(body?.stuckTaskMinutes)) setStuckMinutes(String(body.stuckTaskMinutes));
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, []);

  const stuckValid = /^[0-9]+$/.test(stuckMinutes.trim()) && Number(stuckMinutes) >= 1;

  async function handleSaveStuck(event) {
    event.preventDefault();
    if (!canEdit || !stuckValid || stuckSaving) return;
    setStuckSaving(true);
    setStuckError(null);
    try {
      const saved = await saveStuckTaskMinutes(Number(stuckMinutes));
      if (Number.isInteger(saved?.stuckTaskMinutes)) setStuckMinutes(String(saved.stuckTaskMinutes));
    } catch (e) {
      setStuckError(e.message);
    } finally {
      setStuckSaving(false);
    }
  }

  const minutesValid = /^[0-9]+$/.test(minutes.trim()) && Number(minutes) >= 1;

  async function handleSaveMinutes(event) {
    event.preventDefault();
    if (!canEdit || !minutesValid || minutesSaving) return;
    setMinutesSaving(true);
    setMinutesError(null);
    try {
      const saved = await saveWaitingAlertMinutes(Number(minutes));
      if (Number.isInteger(saved?.waitingAlertMinutes)) setMinutes(String(saved.waitingAlertMinutes));
    } catch (e) {
      setMinutesError(e.message);
    } finally {
      setMinutesSaving(false);
    }
  }

  async function handleSubmit(event) {
    event.preventDefault();
    if (inFlight.current || !canEdit) return;
    inFlight.current = true;
    setSaving(true);
    setError(null);
    try {
      const saved = await saveTeamName(value.trim());
      setTeamName(saved?.teamName ?? value.trim());
      setValue(saved?.teamName ?? value.trim());
    } catch (e) {
      // A 401 is handled globally (auth.jsx opens the login form).
      setError(e.message);
    } finally {
      inFlight.current = false;
      setSaving(false);
    }
  }

  const tooLong = value.trim().length > MAX_TEAM_NAME_LENGTH;

  return (
    <dialog
      ref={ref}
      data-testid="settings-dialog"
      aria-labelledby={titleId}
      onCancel={(e) => {
        e.preventDefault();
        onClose();
      }}
      onClick={(e) => {
        if (e.target === ref.current) onClose();
      }}
      className="m-auto w-full max-w-lg max-h-[90vh] overflow-y-auto rounded-lg bg-white p-0 text-inherit shadow-xl backdrop:bg-black/30 dark:bg-slate-800 dark:text-slate-100"
    >
      <div className="p-4">
        <div className="mb-3 flex items-center justify-between gap-2">
          <h2 id={titleId} className="text-lg font-semibold">
            Settings
          </h2>
          <button type="button" aria-label="Close settings" onClick={onClose} className="rounded border px-2 py-0.5 text-sm">
            ×
          </button>
        </div>
        <form onSubmit={handleSubmit} className="space-y-3">
          <div>
            <label htmlFor="settings-team-name" className="mb-1 block text-sm font-semibold">
              Team name
            </label>
            <input
              id="settings-team-name"
              data-testid="settings-team-name"
              type="text"
              value={canEdit ? value : teamName}
              readOnly={!canEdit}
              maxLength={MAX_TEAM_NAME_LENGTH + 20}
              placeholder="AI Team workflow"
              onChange={(e) => setValue(e.target.value)}
              className="w-full rounded border border-slate-300 dark:border-slate-600 dark:bg-slate-900 p-2 text-sm"
            />
            <p className="mt-1 text-xs text-slate-500 dark:text-slate-400">
              Shown in the title as "DF-AIFactory - &lt;team name&gt;". Leave empty for the default.
            </p>
          </div>
          {error && (
            <p role="alert" className="text-sm text-red-600 dark:text-red-400">
              {error}
            </p>
          )}
          {tooLong && (
            <p role="alert" className="text-sm text-red-600 dark:text-red-400">
              The team name must be at most {MAX_TEAM_NAME_LENGTH} characters.
            </p>
          )}
          <div className="flex justify-end gap-2">
            <button type="button" onClick={onClose} className="rounded border border-slate-300 dark:border-slate-600 px-3 py-1 text-sm">
              {canEdit ? "Cancel" : "Close"}
            </button>
            {canEdit && (
              <button
                type="submit"
                disabled={saving || tooLong}
                className="rounded bg-slate-900 dark:bg-sky-700 px-3 py-1 text-sm font-semibold text-white disabled:opacity-50"
              >
                {saving ? "Saving..." : "Save"}
              </button>
            )}
          </div>
        </form>
        <form onSubmit={handleSaveMinutes} className="mt-4 space-y-2 border-t border-slate-200 dark:border-slate-700 pt-3">
          <label htmlFor="settings-waiting-alert-minutes" className="block text-sm font-semibold">
            Waiting alert (minutes)
          </label>
          <input
            id="settings-waiting-alert-minutes"
            data-testid="settings-waiting-alert-minutes"
            type="number"
            min="1"
            step="1"
            value={minutes}
            readOnly={!canEdit}
            onChange={(e) => setMinutes(e.target.value)}
            className="w-32 rounded border border-slate-300 dark:border-slate-600 dark:bg-slate-900 p-2 text-sm"
          />
          <p className="text-xs text-slate-500 dark:text-slate-400">
            How long a task may wait before an alert is raised. Must be at least 1; the default is 60.
          </p>
          {minutesError && (
            <p role="alert" className="text-sm text-red-600 dark:text-red-400">
              {minutesError}
            </p>
          )}
          {canEdit && (
            <div className="flex justify-end">
              <button
                type="submit"
                disabled={minutesSaving || !minutesValid}
                className="rounded bg-slate-900 dark:bg-sky-700 px-3 py-1 text-sm font-semibold text-white disabled:opacity-50"
              >
                {minutesSaving ? "Saving..." : "Save"}
              </button>
            </div>
          )}
        </form>
        <form onSubmit={handleSaveStuck} className="mt-4 space-y-2 border-t border-slate-200 dark:border-slate-700 pt-3">
          <label htmlFor="settings-stuck-task-minutes" className="block text-sm font-semibold">
            Long-running task threshold (minutes)
          </label>
          <input
            id="settings-stuck-task-minutes"
            data-testid="settings-stuck-task-minutes"
            type="number"
            min="1"
            step="1"
            value={stuckMinutes}
            readOnly={!canEdit}
            onChange={(e) => setStuckMinutes(e.target.value)}
            className="w-32 rounded border border-slate-300 dark:border-slate-600 dark:bg-slate-900 p-2 text-sm"
          />
          <p className="text-xs text-slate-500 dark:text-slate-400">
            A task running longer than this is flagged as taking a long time. Must be at least 1; the default is 10.
          </p>
          {stuckError && (
            <p role="alert" className="text-sm text-red-600 dark:text-red-400">
              {stuckError}
            </p>
          )}
          {canEdit && (
            <div className="flex justify-end">
              <button
                type="submit"
                disabled={stuckSaving || !stuckValid}
                className="rounded bg-slate-900 dark:bg-sky-700 px-3 py-1 text-sm font-semibold text-white disabled:opacity-50"
              >
                {stuckSaving ? "Saving..." : "Save"}
              </button>
            </div>
          )}
        </form>
        <div className="mt-4 flex flex-wrap items-center justify-between gap-2 border-t border-slate-200 dark:border-slate-700 pt-3">
          {canEdit ? (
            <>
              <span data-testid="signed-in-user" className="text-sm text-slate-600 dark:text-slate-300">
                {username ? (
                  <>
                    Signed in as <span className="font-semibold">{username}</span>
                  </>
                ) : (
                  "Signed in"
                )}
              </span>
              <button
                type="button"
                onClick={() => {
                  onClose();
                  logout();
                }}
                className="rounded border border-slate-300 dark:border-slate-600 px-2 py-1 text-sm"
              >
                Log out
              </button>
            </>
          ) : (
            <>
              <span data-testid="read-only-mode" className="text-sm text-slate-600 dark:text-slate-300">
                Read-only
              </span>
              <button
                type="button"
                onClick={() => {
                  onClose();
                  openLogin();
                }}
                className="rounded border border-slate-300 dark:border-slate-600 px-2 py-1 text-sm"
              >
                Log in
              </button>
            </>
          )}
        </div>
      </div>
    </dialog>
  );
}
