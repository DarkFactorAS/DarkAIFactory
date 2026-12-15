import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";

vi.mock("./ProjectSelector.jsx", () => ({ default: () => <div data-testid="project-selector" /> }));

import FiltersSection from "./FiltersSection.jsx";

const KEY = "aidashboard.filtersCollapsed";

function renderFilters() {
  return render(<FiltersSection sortMode="id" setSortMode={() => {}} detailLevel="full" setDetailLevel={() => {}} />);
}

beforeEach(() => window.localStorage.clear());
afterEach(cleanup);

it("is open by default", () => {
  renderFilters();
  expect(screen.getByTestId("filters-body").hidden).toBe(false);
  expect(screen.getByTestId("filters-toggle").getAttribute("aria-expanded")).toBe("true");
});

it("collapses on click and stores the state, then reopens", () => {
  renderFilters();
  const toggle = screen.getByTestId("filters-toggle");
  fireEvent.click(toggle);
  expect(screen.getByTestId("filters-body").hasAttribute("hidden")).toBe(true);
  expect(toggle.getAttribute("aria-expanded")).toBe("false");
  expect(toggle.getAttribute("aria-label")).toBe("Expand filters");
  expect(window.localStorage.getItem(KEY)).toBe("true");
  fireEvent.click(toggle);
  expect(screen.getByTestId("filters-body").hasAttribute("hidden")).toBe(false);
  expect(toggle.getAttribute("aria-label")).toBe("Collapse filters");
  expect(window.localStorage.getItem(KEY)).toBe("false");
});

it("renders collapsed when 'true' is stored", () => {
  window.localStorage.setItem(KEY, "true");
  renderFilters();
  expect(screen.getByTestId("filters-body").hasAttribute("hidden")).toBe(true);
  expect(screen.getByTestId("filters-toggle").getAttribute("aria-expanded")).toBe("false");
});

it("keeps the Sort select in the DOM when collapsed", () => {
  window.localStorage.setItem(KEY, "true");
  renderFilters();
  expect(screen.getByTestId("ai-task-sort")).toBeTruthy();
});
