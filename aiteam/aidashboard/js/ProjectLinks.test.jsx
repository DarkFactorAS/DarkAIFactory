// @vitest-environment jsdom
import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { cleanup, render, screen, waitFor } from "@testing-library/react";

vi.mock("./auth.jsx", () => ({ apiFetch: (...a) => fetch(...a) }));
import ProjectLinks from "./ProjectLinks.jsx";
import { PROJECTS_CHANGED_EVENT } from "./agentApi.js";

let fetchMock;
beforeEach(() => {
  fetchMock = vi.fn();
  vi.stubGlobal("fetch", fetchMock);
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

const ok = (body) => ({ ok: true, status: 200, headers: { get: () => null }, json: async () => body });

test("renders a sorted tile per project with a valid http(s) URL", async () => {
  fetchMock.mockResolvedValue(ok([
    { projectKey: "ZED", websiteUrl: "https://zed.example.com/" },
    { projectKey: "ABC", websiteUrl: "http://abc.example.com" },
  ]));
  render(<ProjectLinks />);
  const tile = await screen.findByTestId("project-link-ABC");
  expect(tile.textContent).toBe("ABC");
  expect(tile.getAttribute("href")).toBe("http://abc.example.com");
  expect(tile.getAttribute("target")).toBe("_blank");
  expect(tile.getAttribute("rel")).toBe("noopener noreferrer");
  expect(tile.getAttribute("title")).toBe("http://abc.example.com");
  expect(screen.getByText("Project websites")).toBeTruthy();
  const tiles = screen.getAllByTestId(/^project-link-/);
  expect(tiles.map((t) => t.textContent)).toEqual(["ABC", "ZED"]);
});

test("skips null, empty, javascript: and ftp: URLs", async () => {
  fetchMock.mockResolvedValue(ok([
    { projectKey: "OK", websiteUrl: "https://ok.example.com" },
    { projectKey: "NUL", websiteUrl: null },
    { projectKey: "EMP", websiteUrl: "" },
    { projectKey: "JS", websiteUrl: "javascript:alert(1)" },
    { projectKey: "FTP", websiteUrl: "ftp://files.example.com" },
  ]));
  render(<ProjectLinks />);
  await screen.findByTestId("project-link-OK");
  expect(screen.getAllByTestId(/^project-link-/)).toHaveLength(1);
});

test("renders nothing when no project has a URL", async () => {
  fetchMock.mockResolvedValue(ok([{ projectKey: "A", websiteUrl: null }]));
  const { container } = render(<ProjectLinks />);
  await waitFor(() => expect(fetchMock).toHaveBeenCalled());
  expect(container.innerHTML).toBe("");
});

test("projects-changed event triggers a re-fetch", async () => {
  fetchMock.mockResolvedValue(ok([]));
  render(<ProjectLinks />);
  await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));
  fetchMock.mockResolvedValue(ok([{ projectKey: "NEW", websiteUrl: "https://new.example.com" }]));
  window.dispatchEvent(new Event(PROJECTS_CHANGED_EVENT));
  await screen.findByTestId("project-link-NEW");
  expect(fetchMock).toHaveBeenCalledTimes(2);
});
