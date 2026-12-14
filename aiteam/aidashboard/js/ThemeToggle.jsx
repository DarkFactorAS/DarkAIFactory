export default function ThemeToggle({ theme, onChange }) {
  return (
    <label className="flex items-center gap-2 text-sm text-slate-900 dark:text-white">
      <span>Theme</span>
      <select
        value={theme}
        onChange={(event) => onChange(event.target.value)}
        className="rounded border border-slate-300 bg-white text-slate-900 dark:border-slate-500 dark:bg-slate-800 dark:text-white px-2 py-1"
      >
        <option value="system">System</option>
        <option value="light">Light</option>
        <option value="dark">Dark</option>
      </select>
    </label>
  );
}
