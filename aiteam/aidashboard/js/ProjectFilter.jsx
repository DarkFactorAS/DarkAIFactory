import { useState } from "react";

// The projects switched off in a project filter, kept in localStorage under `storageKey`. Stored as the hidden ones, so
// a new project is shown by default.
export function useHiddenProjects(storageKey) {
  const [hidden, setHidden] = useState(() => {
    try {
      const value = JSON.parse(window.localStorage.getItem(storageKey) ?? "[]");
      return Array.isArray(value) ? value.filter((key) => typeof key === "string") : [];
    } catch {
      return [];
    }
  });
  const toggle = (project) => {
    const next = hidden.includes(project) ? hidden.filter((key) => key !== project) : [...hidden, project];
    setHidden(next);
    try {
      window.localStorage.setItem(storageKey, JSON.stringify(next));
    } catch {
      // storage may be blocked; the filter then only lasts for this page
    }
  };
  return [hidden, toggle];
}

// One toggle button per project (all on by default). Switched-off projects are struck through. `counts` (optional)
// maps a project to the number shown after its name. Renders nothing for fewer than two projects.
export default function ProjectFilter({ projects, hidden, onToggle, counts, label, testId }) {
  if (!projects || projects.length < 2) return null;
  return (
    <div role="group" aria-label={label} data-testid={`${testId}-filter`} className="mb-3 flex flex-wrap gap-1">
      {projects.map((project) => {
        const shown = !hidden.includes(project);
        const count = counts?.get(project);
        return (
          <button
            key={project}
            type="button"
            aria-pressed={shown}
            data-testid={`${testId}-toggle`}
            title={shown ? `Hide ${project}` : `Show ${project}`}
            onClick={() => onToggle(project)}
            className={
              "rounded-full border px-2 py-0.5 text-xs font-semibold " +
              (shown
                ? "border-sky-600 bg-sky-600 text-white dark:border-sky-500 dark:bg-sky-700"
                : "border-slate-300 bg-white text-slate-500 line-through dark:border-slate-600 dark:bg-slate-900 dark:text-slate-400")
            }
          >
            {project}
            {count !== undefined ? ` (${count})` : ""}
          </button>
        );
      })}
    </div>
  );
}
