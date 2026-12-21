import { afterEach, expect, it, vi } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import VoiceOverlay from "./VoiceOverlay.jsx";

afterEach(cleanup);

const setup = (props = {}) => {
  const onStop = vi.fn();
  const result = render(<VoiceOverlay engineLabel="Web Speech" interim="" onStop={onStop} {...props} />);
  return { onStop, ...result };
};

it("renders a Listening dialog in document.body with the pulse", () => {
  setup();
  const dialog = screen.getByRole("dialog", { name: "Listening" });
  expect(dialog.parentElement.parentElement).toBe(document.body);
  expect(screen.getByTestId("voice-pulse")).toBeTruthy();
});

it("stops on Space and Escape but not on a repeated Space", () => {
  const { onStop } = setup();
  fireEvent.keyDown(window, { key: " ", code: "Space" });
  expect(onStop).toHaveBeenCalledTimes(1);
  fireEvent.keyDown(window, { key: "Escape" });
  expect(onStop).toHaveBeenCalledTimes(2);
  fireEvent.keyDown(window, { key: " ", code: "Space", repeat: true });
  expect(onStop).toHaveBeenCalledTimes(2);
});

it("stops listening for Space after unmount", () => {
  const { onStop, unmount } = setup();
  unmount();
  fireEvent.keyDown(window, { key: " ", code: "Space" });
  expect(onStop).not.toHaveBeenCalled();
});
