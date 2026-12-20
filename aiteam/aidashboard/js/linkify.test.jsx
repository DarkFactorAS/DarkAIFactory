// @vitest-environment jsdom
import { afterEach, expect, it } from "vitest";
import { cleanup, render } from "@testing-library/react";
import { linkifyText } from "./linkify.jsx";

afterEach(cleanup);

const renderText = (text) => render(<p data-testid="c">{linkifyText(text)}</p>).container.querySelector("p");

it("links a bare URL", () => {
  const url = "https://example.com/a/b?x=1";
  const p = renderText(url);
  const links = p.querySelectorAll("a");
  expect(links).toHaveLength(1);
  expect(links[0].getAttribute("href")).toBe(url);
  expect(links[0].getAttribute("target")).toBe("_blank");
  expect(links[0].getAttribute("rel")).toBe("noopener noreferrer");
  expect(links[0].textContent).toBe(url);
});

it("keeps a closing parenthesis outside the link", () => {
  const input = "See #632 (https://github.com/DarkFactorAS/DarkAIFactory/pull/632)";
  const p = renderText(input);
  expect(p.querySelector("a").getAttribute("href")).toBe("https://github.com/DarkFactorAS/DarkAIFactory/pull/632");
  expect(p.textContent).toBe(input);
});

it("excludes a sentence-ending period", () => {
  const p = renderText("Go to https://example.com/x.");
  expect(p.querySelector("a").getAttribute("href")).toBe("https://example.com/x");
  expect(p.textContent).toBe("Go to https://example.com/x.");
});

it("links two URLs", () => {
  const p = renderText("a https://one.com/1, b HTTP://two.com/2 c");
  const links = p.querySelectorAll("a");
  expect(links).toHaveLength(2);
  expect(links[0].getAttribute("href")).toBe("https://one.com/1");
  expect(links[1].getAttribute("href")).toBe("HTTP://two.com/2");
});

it("leaves text without URLs alone", () => {
  const p = renderText("nothing to see, www.example.com");
  expect(p.querySelector("a")).toBeNull();
  expect(p.textContent).toBe("nothing to see, www.example.com");
});

it("does not link javascript: URLs", () => {
  expect(renderText("javascript:alert(1)").querySelector("a")).toBeNull();
});

it("returns null and empty string unchanged", () => {
  expect(linkifyText(null)).toBeNull();
  expect(linkifyText("")).toBe("");
  expect(linkifyText(undefined)).toBeUndefined();
});

it("keeps a balanced parenthesis pair in the URL", () => {
  const url = "https://en.wikipedia.org/wiki/Foo_(bar)";
  const p = renderText(`see ${url}`);
  expect(p.querySelector("a").getAttribute("href")).toBe(url);
});

it("keeps newlines in multi-line text", () => {
  const input = "line one\nhttps://example.com/x\n\nline  three";
  const p = renderText(input);
  expect(p.querySelectorAll("a")).toHaveLength(1);
  expect(p.textContent).toBe(input);
});
