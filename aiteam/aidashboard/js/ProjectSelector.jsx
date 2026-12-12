import { useProjectSelection } from "./useProjectSelection.jsx";

const toggleClass = (on) =>
  "rounded-full border px-3 py-1 text-xs font-semibold focus:outline-none focus:ring-2 focus:ring-sky-400 " +
  (on
    ? "border-sky-600 bg-sky-600 text-white dark:border-sky-500 dark:bg-sky-700"
    : "border-slate-300 bg-white text-slate-500 dark:border-slate-600 dark:bg-slate-900 dark:text-slate-400");

// Multi-select project toggles with an "All" toggle, bound to the shared project selection. The project list is public,
// so this also renders when logged out. "All" is on when every project is on; pressing it turns every project on.
export default function ProjectSelector() {
  const { projects, isSelected, toggle, selectAll } = useProjectSelection();
  if (projects.length === 0) return null;
  const allOn = projects.every((key) => isSelected(key));
  return (
    <div role="group" aria-label="Projects" data-testid="project-selector" className="mb-4 flex flex-wrap gap-1">
      <button type="button" aria-pressed={allOn} data-testid="project-selector-all" onClick={selectAll} className={toggleClass(allOn)}>
        All
      </button>
      {projects.map((key) => {
        const on = isSelected(key);
        return (
          <button
            key={key}
            type="button"
            aria-pressed={on}
            data-testid="project-selector-toggle"
            onClick={() => toggle(key)}
            className={toggleClass(on)}
          >
            {key}
          </button>
        );
      })}
    </div>
  );
}
