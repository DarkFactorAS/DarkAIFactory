import { useProjectSelection } from "./useProjectSelection.jsx";

const ON = "border-sky-700 bg-sky-700 text-white dark:border-sky-500 dark:bg-sky-700";
const OFF = "border-slate-300 bg-white text-slate-500 dark:border-slate-600 dark:bg-slate-900 dark:text-slate-400";

// Shared project selector for the dashboard and analytics panels. The project list is available without a login.
export default function ProjectSelector() {
  const { projects, isSelected, toggle, selectAll, deselectAll } = useProjectSelection();
  if (!projects || projects.length === 0) return null;
  const allOn = projects.every((key) => isSelected(key));
  return (
    <section
      data-testid="project-selector"
      aria-label="Projects"
      className="rounded-lg bg-white p-3 shadow dark:bg-slate-800"
    >
      <p className="mb-1 text-xs text-slate-500 dark:text-slate-400" data-testid="project-selector-scope">
        Filters agent slots, task panels, and Solved by project analytics
      </p>
      <div role="group" aria-label="Projects" className="flex flex-wrap gap-1">
        <button
          type="button"
          aria-pressed={allOn}
          data-testid="project-selector-all"
          title={allOn ? "Hide all projects" : "Show all projects"}
          onClick={() => (allOn ? deselectAll() : selectAll())}
          className={"rounded-full border px-2 py-0.5 text-xs font-semibold focus:outline-none focus:ring-2 focus:ring-sky-400 " + (allOn ? ON : OFF + " line-through")}
        >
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
              title={on ? `Hide ${key}` : `Show ${key}`}
              onClick={() => toggle(key)}
              className={"rounded-full border px-2 py-0.5 text-xs font-semibold focus:outline-none focus:ring-2 focus:ring-sky-400 " + (on ? ON : OFF + " line-through")}
            >
              {key}
            </button>
          );
        })}
      </div>
    </section>
  );
}
