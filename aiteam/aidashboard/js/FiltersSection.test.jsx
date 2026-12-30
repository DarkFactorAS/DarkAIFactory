import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";

vi.mock("./ProjectSelector.jsx", () => ({ default: () => <div data-testid="project-selector" /> }));

import FiltersSection from "./FiltersSection.jsx";
import { CARD_DETAIL_LEVELS } from "./cardDetailLevel.js";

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

it("renders the Detail selector as a labelled button group", () => {
  renderFilters();
  const group = screen.getByTestId("ai-card-detail-level");
  expect(group.getAttribute("role")).toBe("group");
  expect(screen.getByRole("group", { name: "Detail" })).toBe(group);
  expect(group.tagName).not.toBe("SELECT");
  const buttons = group.querySelectorAll("button");
  expect(buttons.length).toBe(CARD_DETAIL_LEVELS.length);
  expect([...buttons].map((b) => b.textContent)).toEqual(["Full", "Medium", "Small"]);
});

it("marks only the current detail level as pressed", () => {
  render(<FiltersSection sortMode="id" setSortMode={() => {}} detailLevel="medium" setDetailLevel={() => {}} />);
  for (const level of CARD_DETAIL_LEVELS) {
    expect(screen.getByTestId(`ai-card-detail-level-${level}`).getAttribute("aria-pressed")).toBe(String(level === "medium"));
  }
});

it("calls setDetailLevel when a detail button is clicked", () => {
  const setDetailLevel = vi.fn();
  render(<FiltersSection sortMode="id" setSortMode={() => {}} detailLevel="full" setDetailLevel={setDetailLevel} />);
  fireEvent.click(screen.getByTestId("ai-card-detail-level-small"));
  expect(setDetailLevel).toHaveBeenCalledWith("small");
});

it("keeps the chevron as the last child of the toggle (DFAI-809)", () => {
  renderFilters();
  const toggle = screen.getByTestId("filters-toggle");
  expect(toggle.lastElementChild.tagName.toLowerCase()).toBe("svg");
  expect(toggle.firstElementChild.textContent).toBe("Filters");
});
