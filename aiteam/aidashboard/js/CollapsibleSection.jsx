// Collapsible block for the config page. Closed by default; the open state is local only
// (intentionally not persisted).
export default function CollapsibleSection({ title, children, testId }) {
  return (
    <details
      data-testid={testId}
      className="group rounded border border-slate-200 dark:border-slate-700 bg-white dark:bg-slate-900"
    >
      <summary className="cursor-pointer select-none px-3 py-2 text-sm font-semibold text-slate-800 dark:text-slate-100 hover:bg-slate-50 dark:hover:bg-slate-800">
        {title}
      </summary>
      <div className="border-t border-slate-200 dark:border-slate-700 p-3">{children}</div>
    </details>
  );
}
