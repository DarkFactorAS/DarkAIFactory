import { afterEach, expect, it, vi } from "vitest";
import { buildLogQuery, listLogLevels, listLogs } from "./logApi.js";

const json = (body, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

afterEach(() => vi.unstubAllGlobals());

it("leaves out empty and blank filters", () => {
  expect(buildLogQuery({ page: 1, id: "", message: "  ", groupname: undefined, loglevel: null })).toBe("page=1");
});

it("includes set filters", async () => {
  const fetchMock = vi.fn(() => Promise.resolve(json({ items: [] })));
  vi.stubGlobal("fetch", fetchMock);
  await listLogs({ page: 2, pageSize: 50, id: "5", groupname: "a b", createdFrom: "2026-01-01T00:00:01" });
  const url = fetchMock.mock.calls[0][0];
  expect(url).toContain("page=2&pageSize=50&id=5&groupname=a+b&createdFrom=2026-01-01T00%3A00%3A01");
  expect(url).not.toContain("message");
});

it("calls with no params and throws the server error", async () => {
  vi.stubGlobal("fetch", vi.fn(() => Promise.resolve(json({ error: "bad" }, 400))));
  await expect(listLogs()).rejects.toThrow("bad");
  await expect(listLogLevels()).rejects.toThrow("bad");
});

it("uses a generic message when the body is not json", async () => {
  vi.stubGlobal("fetch", vi.fn(() => Promise.resolve(new Response("x", { status: 500 }))));
  await expect(listLogLevels()).rejects.toThrow("Request failed (500)");
});
