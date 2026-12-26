// Turns http(s) URLs in plain text into safe, clickable links (DFAI-677).
// Returns an array of strings and <a> elements whose text joins back to the input.
// Null, undefined and empty strings are returned unchanged.
const URL_PATTERN = /https?:\/\/[^\s<>"']+/gi;
const TRAILING = new Set([")", ".", ",", ";", ":", "!", "?"]);

const count = (s, ch) => s.split(ch).length - 1;

export function linkifyText(text) {
  if (text === null || text === undefined || text === "") return text;
  const input = String(text);
  const parts = [];
  let last = 0;
  for (const match of input.matchAll(URL_PATTERN)) {
    let url = match[0];
    while (url.length > 0) {
      const ch = url[url.length - 1];
      if (!TRAILING.has(ch)) break;
      if (ch === ")" && count(url, ")") <= count(url, "(")) break;
      // Within a query string or fragment, trailing punctuation is ambiguous
      // (e.g. `?q=hello!`), so keep it as part of the URL.
      if (ch !== ")" && /[?#]/.test(url.slice(0, -1))) break;
      url = url.slice(0, -1);
    }
    if (url.length === 0) continue;
    if (match.index > last) parts.push(input.slice(last, match.index));
    parts.push(
      <a
        key={`link-${parts.length}`}
        href={url}
        target="_blank"
        rel="noopener noreferrer"
        className="break-all text-sky-700 hover:underline dark:text-sky-400"
      >
        {url}
      </a>,
    );
    last = match.index + url.length;
  }
  if (last < input.length) parts.push(input.slice(last));
  return parts;
}
