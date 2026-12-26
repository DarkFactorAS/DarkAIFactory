import { useDroppable } from "@dnd-kit/core";
import { useSortable } from "@dnd-kit/sortable";
import { CSS } from "@dnd-kit/utilities";
import WidgetDragHandle from "./WidgetDragHandle.jsx";

// A widget wrapper that can be sorted within and between the left and right columns.
export default function SortableWidget({ id, className = "", children }) {
  const { attributes, listeners, setNodeRef, setActivatorNodeRef, transform, transition, isDragging } = useSortable({ id });
  const style = { transform: CSS.Transform.toString(transform), transition, opacity: isDragging ? 0.6 : undefined };
  return (
    <div ref={setNodeRef} style={style} data-testid={`widget-${id}`} data-widget-id={id} className={("relative flex flex-col " + className).trim()}>
      <WidgetDragHandle id={id} setActivatorNodeRef={setActivatorNodeRef} attributes={attributes} listeners={listeners} />
      {children}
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
