// @vitest-environment jsdom
import { afterEach, expect, test } from "vitest";
import { cleanup, render, screen } from "@testing-library/react";
import WidgetDragHandle from "./WidgetDragHandle.jsx";
import { WidgetDragContext } from "./SortableWidget.jsx";

afterEach(cleanup);

test("renders nothing without a drag context", () => {
  const { container } = render(<WidgetDragHandle />);
  expect(container.firstChild).toBeNull();
});

test("renders a labelled button with a provided context", () => {
  const value = { id: "filters", setActivatorNodeRef: () => {}, attributes: { tabIndex: 0 }, listeners: {} };
  render(
    <WidgetDragContext.Provider value={value}>
      <WidgetDragHandle />
    </WidgetDragContext.Provider>
  );
  const btn = screen.getByTestId("widget-drag-filters");
  expect(btn.getAttribute("aria-label")).toBe("Move Filters");
});
