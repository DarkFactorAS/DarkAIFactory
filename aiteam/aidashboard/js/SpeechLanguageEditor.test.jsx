import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";

vi.mock("./agentApi.js", () => ({
  getSpeechLanguage: vi.fn(),
  saveSpeechLanguage: vi.fn(),
}));

import * as api from "./agentApi.js";
import SpeechLanguageEditor from "./SpeechLanguageEditor.jsx";

const select = () => screen.getByTestId("settings-speech-language");

beforeEach(() => {
  vi.resetAllMocks();
  api.getSpeechLanguage.mockResolvedValue({ speechLanguage: "en-US" });
});
afterEach(cleanup);

it("loads and shows the stored value", async () => {
  render(<SpeechLanguageEditor />);
  expect(screen.getByLabelText("Speech language")).toBe(select());
  await waitFor(() => expect(select().value).toBe("en-US"));
});

it("keeps nb-NO when loading fails", async () => {
  api.getSpeechLanguage.mockRejectedValue(new Error("x"));
  render(<SpeechLanguageEditor />);
  await Promise.resolve();
  expect(select().value).toBe("nb-NO");
});

it("saves en-US after selecting it", async () => {
  api.getSpeechLanguage.mockResolvedValue({ speechLanguage: "nb-NO" });
  api.saveSpeechLanguage.mockResolvedValue({ speechLanguage: "en-US" });
  render(<SpeechLanguageEditor />);
  await waitFor(() => expect(api.getSpeechLanguage).toHaveBeenCalled());
  fireEvent.change(select(), { target: { value: "en-US" } });
  fireEvent.click(screen.getByRole("button", { name: "Save" }));
  await waitFor(() => expect(api.saveSpeechLanguage).toHaveBeenCalledWith("en-US"));
  await waitFor(() => expect(select().value).toBe("en-US"));
});

it("shows a save error in role=alert", async () => {
  api.saveSpeechLanguage.mockRejectedValue(new Error("nope"));
  render(<SpeechLanguageEditor />);
  fireEvent.click(screen.getByRole("button", { name: "Save" }));
  expect((await screen.findByRole("alert")).textContent).toBe("nope");
});
