import { WIDGETS } from "./widgetLayout.js";

// Small handle in its own row above the widget (top-right, in flow so it never overlaps header controls); only the handle starts a drag, never the whole card.
export default function WidgetDragHandle({ id, setActivatorNodeRef, attributes, listeners }) {
  const label = `Move ${WIDGETS.find((w) => w.id === id)?.label ?? id}`;
  return (
    <button
      type="button"
      ref={setActivatorNodeRef}
      data-testid={`widget-drag-${id}`}
      aria-label={label}
      title={label}
      className="mb-1 shrink-0 self-end cursor-grab touch-none rounded px-1 text-xs leading-none text-slate-400 hover:text-slate-600 focus:outline-none focus:ring-2 focus:ring-sky-400 dark:text-slate-500 dark:hover:text-slate-300"
      {...attributes}
      {...listeners}
    >
      ⋮⋮
    </button>
  );
}
