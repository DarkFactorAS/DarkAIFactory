import { afterEach, describe, expect, it } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import ProjectSelector from "./ProjectSelector.jsx";
import { ProjectSelectionProvider } from "./useProjectSelection.jsx";
import { createProjectSelectionStore } from "./projectSelectionStore.js";

afterEach(cleanup);

function setup() {
  const data = new Map();
  const storage = { getItem: (k) => data.get(k) ?? null, setItem: (k, v) => data.set(k, String(v)) };
  const store = createProjectSelectionStore(storage);
  store.setProjects([{ projectKey: "A" }, { projectKey: "B" }]);
  render(
    <ProjectSelectionProvider store={store}>
      <ProjectSelector />
    </ProjectSelectionProvider>
  );
  return store;
}
const states = () => screen.getAllByTestId("project-selector-toggle").map((b) => b.getAttribute("aria-pressed"));
const all = () => screen.getByTestId("project-selector-all");

describe("ProjectSelector All toggle", () => {
  it("toggles all on -> all off -> all on", () => {
    setup();
    expect(all().getAttribute("aria-pressed")).toBe("true");
    fireEvent.click(all());
    expect(all().getAttribute("aria-pressed")).toBe("false");
    expect(states()).toEqual(["false", "false"]);
    fireEvent.click(all());
    expect(all().getAttribute("aria-pressed")).toBe("true");
    expect(states()).toEqual(["true", "true"]);
  });

  it("turns everything on when only some are on", () => {
    setup();
    fireEvent.click(screen.getAllByTestId("project-selector-toggle")[0]);
    expect(all().getAttribute("aria-pressed")).toBe("false");
    fireEvent.click(all());
    expect(states()).toEqual(["true", "true"]);
  });
});
