import { useEffect, useRef, useState } from "react";
import { getSpeechLanguage, saveSpeechLanguage } from "./agentApi.js";

export const SPEECH_LANGUAGES = [
  { value: "nb-NO", label: "Norsk bokmål (nb-NO)" },
  { value: "en-US", label: "English (US) (en-US)" },
];

// Config-page editor for the team speech language (logged-in users only). A load failure keeps nb-NO,
// and a late load never overwrites a change the user already made.
export default function SpeechLanguageEditor() {
  const [value, setValue] = useState("nb-NO");
  const [error, setError] = useState(null);
  const [saving, setSaving] = useState(false);
  const editedRef = useRef(false);

  useEffect(() => {
    let cancelled = false;
    getSpeechLanguage()
      .then((body) => {
        if (!cancelled && !editedRef.current && typeof body?.speechLanguage === "string") setValue(body.speechLanguage);
      })
      .catch(() => {});
    return () => {
      cancelled = true;
    };
  }, []);

  async function handleSave(event) {
    event.preventDefault();
    if (saving) return;
    editedRef.current = true;
    setSaving(true);
    setError(null);
    try {
      const saved = await saveSpeechLanguage(value);
      if (typeof saved?.speechLanguage === "string") setValue(saved.speechLanguage);
    } catch (e) {
      setError(e.message);
    } finally {
      setSaving(false);
    }
  }

  return (
    <form onSubmit={handleSave} className="space-y-2">
      <label htmlFor="settings-speech-language" className="block text-sm font-semibold">
        Speech language
      </label>
      <select
        id="settings-speech-language"
        data-testid="settings-speech-language"
        value={value}
        disabled={saving}
        onChange={(e) => {
          editedRef.current = true;
          setValue(e.target.value);
        }}
        className="rounded border border-slate-300 dark:border-slate-600 dark:bg-slate-900 px-2 py-1 text-sm"
      >
        {SPEECH_LANGUAGES.map((l) => (
          <option key={l.value} value={l.value}>
            {l.label}
          </option>
        ))}
      </select>
      <p className="text-xs text-slate-500 dark:text-slate-400">Language used by the microphone in the New task bar (browser Web Speech).</p>
      {error && (
        <p role="alert" className="text-sm text-red-600 dark:text-red-400">
          {error}
        </p>
      )}
      <div className="flex justify-end">
        <button
          type="submit"
          disabled={saving}
          className="rounded bg-slate-900 dark:bg-sky-700 px-3 py-1 text-sm font-semibold text-white disabled:opacity-50"
        >
          {saving ? "Saving..." : "Save"}
        </button>
      </div>
    </form>
  );
}
