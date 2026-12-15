import { useEffect, useRef, useState } from "react";
import { saveTeamName } from "./agentApi.js";
import { MAX_TEAM_NAME_LENGTH, useTeamName } from "./useTeamName.jsx";

// Config-page editor for the team name (shown to logged-in users only).
export default function TeamNameEditor() {
  const { teamName, setTeamName } = useTeamName();
  const inFlight = useRef(false);
  const [value, setValue] = useState(teamName);
  const [error, setError] = useState(null);
  const [saving, setSaving] = useState(false);
  const syncedTeamName = useRef(teamName);

  // The team name may load after mount. Keep the draft in sync with the loaded name
  // unless the user has already edited it, so Save never overwrites the name with a stale draft.
  useEffect(() => {
    const previous = syncedTeamName.current;
    syncedTeamName.current = teamName;
    setValue((current) => (current === previous ? teamName : current));
  }, [teamName]);

  async function handleSubmit(event) {
    event.preventDefault();
    if (inFlight.current) return;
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
    <form onSubmit={handleSubmit} className="space-y-3">
      <div>
        <label htmlFor="settings-team-name" className="mb-1 block text-sm font-semibold">
          Team name
        </label>
        <input
          id="settings-team-name"
          data-testid="settings-team-name"
          type="text"
          value={value}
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
        <button
          type="submit"
          disabled={saving || tooLong}
          className="rounded bg-slate-900 dark:bg-sky-700 px-3 py-1 text-sm font-semibold text-white disabled:opacity-50"
        >
          {saving ? "Saving..." : "Save"}
        </button>
      </div>
    </form>
  );
}
