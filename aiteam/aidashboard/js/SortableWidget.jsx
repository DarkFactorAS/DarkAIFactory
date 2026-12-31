import { useDroppable } from "@dnd-kit/core";
import { useSortable } from "@dnd-kit/sortable";
import { CSS } from "@dnd-kit/utilities";
import { createContext, useMemo } from "react";
import WidgetDragHandle from "./WidgetDragHandle.jsx";

// Gives the drag handle (rendered inline in a widget header) access to the sortable activator.
export const WidgetDragContext = createContext(null);

// Widgets that render <WidgetDragHandle /> themselves in their header (so no floating handle is added).
const INLINE_HANDLE_WIDGETS = new Set(["filters", "jira", "agents", "backlog", "orbs", "completed", "projectLinks", "usage"]);

// A widget wrapper that can be sorted within and between the left and right columns.
export default function SortableWidget({ id, className = "", children }) {
  const { attributes, listeners, setNodeRef, setActivatorNodeRef, transform, transition, isDragging } = useSortable({ id });
  const style = { transform: CSS.Transform.toString(transform), transition, opacity: isDragging ? 0.6 : undefined };
  const value = useMemo(() => ({ id, setActivatorNodeRef, attributes, listeners }), [id, setActivatorNodeRef, attributes, listeners]);
  return (
    <div ref={setNodeRef} style={style} data-testid={`widget-${id}`} data-widget-id={id} className={("relative flex flex-col " + className).trim()}>
      <WidgetDragContext.Provider value={value}>
        {!INLINE_HANDLE_WIDGETS.has(id) && <div className="absolute left-1 top-1 z-10"><WidgetDragHandle /></div>}
        {children}</WidgetDragContext.Provider>
    </div>
  );
}

// Column container that is also a drop target, so a widget can be dropped into an empty column.
export function DroppableColumn({ column, testId, children }) {
  const { setNodeRef } = useDroppable({ id: `column-${column}` });
  return (
    <div ref={setNodeRef} data-testid={testId} className="flex min-w-0 flex-col gap-6">
      {children}
    </div>
  );
}
