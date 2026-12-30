import { useContext } from "react";
import { WidgetDragContext } from "./SortableWidget.jsx";
import { WIDGETS } from "./widgetLayout.js";

// Small handle inline in the widget header, on the left of the title; only the handle starts a drag, never the whole card.
// Renders nothing outside a SortableWidget.
export default function WidgetDragHandle() {
  const ctx = useContext(WidgetDragContext);
  if (!ctx) return null;
  const { id, setActivatorNodeRef, attributes, listeners } = ctx;
  const label = `Move ${WIDGETS.find((w) => w.id === id)?.label ?? id}`;
  return (
    <button
      type="button"
      ref={setActivatorNodeRef}
      data-testid={`widget-drag-${id}`}
      aria-label={label}
      title={label}
      className="shrink-0 cursor-grab touch-none rounded px-1 text-xs leading-none text-slate-400 hover:text-slate-600 focus:outline-none focus:ring-2 focus:ring-sky-400 dark:text-slate-500 dark:hover:text-slate-300"
      {...attributes}
      {...listeners}
    >
      ⋮⋮
    </button>
  );
}
