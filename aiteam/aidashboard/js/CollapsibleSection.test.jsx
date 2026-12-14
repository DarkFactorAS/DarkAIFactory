import { afterEach, expect, it } from "vitest";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import CollapsibleSection from "./CollapsibleSection.jsx";

afterEach(cleanup);

it("is closed by default and shows its title and children", () => {
  render(<CollapsibleSection title="My section" testId="sec"><p>Body</p></CollapsibleSection>);
  const details = screen.getByTestId("sec");
  expect(details.tagName).toBe("DETAILS");
  expect(details.open).toBe(false);
  expect(screen.getByText("My section").tagName).toBe("SUMMARY");
  expect(screen.getByText("Body")).toBeTruthy();
});

it("can be expanded and collapsed", () => {
  render(<CollapsibleSection title="T" testId="sec"><p>Body</p></CollapsibleSection>);
  const details = screen.getByTestId("sec");
  const summary = screen.getByText("T");
  expect(details.open).toBe(false);
  fireEvent.click(summary);
  expect(details.open).toBe(true);
  fireEvent.click(summary);
  expect(details.open).toBe(false);
});
