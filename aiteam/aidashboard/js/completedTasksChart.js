// Pure helpers for the "completed tasks" charts (7 local days, 7 ISO weeks,
// 7 local months). No React imports. Buckets are only complete if the caller
// supplies tasks covering the whole bucket range (about 7 weeks / 7 months);
// the short server ranges (`last24Hours`, `last7Days`) are insufficient on
// their own, so older week/month buckets will be empty or partial unless the
// caller also supplies `last7Weeks` / `last7Months` data.

const DAYS = 7;
const LETTERS = ["S", "M", "T", "W", "T", "F", "S"]; // indexed by Date#getDay() (0 = Sunday)

const pad = (n) => String(n).padStart(2, "0");

const toDateKey = (d) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;

const num = (v) => (typeof v === "number" && Number.isFinite(v) ? v : 0);

/**
 * Buckets completed tasks into the last 7 LOCAL calendar days (oldest first,
 * last entry = today).
 *
 * NOTE: the server window for days is 7×24h, not 7 local calendar days, so the
 * oldest local day may be partial and therefore undercount. Week and month
 * bucketing require callers to supply a longer window of tasks.
 */
export function bucketByLocalDay(tasks, now = new Date()) {
  const buckets = [];
  const byKey = new Map();
  for (let i = DAYS - 1; i >= 0; i--) {
    const date = new Date(now.getFullYear(), now.getMonth(), now.getDate() - i);
    const bucket = {
      dateKey: toDateKey(date),
      date,
      letter: LETTERS[date.getDay()],
      label: date.toLocaleDateString("en-GB", { weekday: "short", day: "numeric", month: "short" }).replace(",", ""),
      isToday: i === 0,
      count: 0,
      costUsd: 0,
      aiDurationMs: 0,
      tasks: [],
    };
    buckets.push(bucket);
    byKey.set(bucket.dateKey, bucket);
  }

  for (const task of tasks ?? []) {
    if (!task || task.completedAt == null) continue;
    const completed = new Date(task.completedAt);
    const time = completed.getTime();
    if (Number.isNaN(time)) continue;
    const bucket = byKey.get(toDateKey(completed));
    if (!bucket) continue;
    bucket.count += 1;
    bucket.costUsd += num(task.costUsd);
    bucket.aiDurationMs += num(task.aiDurationMs);
    bucket.tasks.push(task);
  }

  for (const bucket of buckets) {
    bucket.tasks.sort((a, b) => new Date(b.completedAt).getTime() - new Date(a.completedAt).getTime());
  }
  return buckets;
}

const MONTH_LETTERS = ["J", "F", "M", "A", "M", "J", "J", "A", "S", "O", "N", "D"];

/** Monday 00:00 local of the week containing `d` (local date arithmetic, DST safe). */
const mondayOf = (d) => new Date(d.getFullYear(), d.getMonth(), d.getDate() - ((d.getDay() + 6) % 7));

/** ISO-8601 week number and week-year for a Monday (local date). */
function isoWeekOf(monday) {
  // The Thursday of the week decides the ISO year. Work in UTC to avoid DST effects.
  const thu = Date.UTC(monday.getFullYear(), monday.getMonth(), monday.getDate() + 3);
  const year = new Date(thu).getUTCFullYear();
  const dayOfYear = Math.round((thu - Date.UTC(year, 0, 1)) / 86400000);
  return { week: Math.floor(dayOfYear / 7) + 1, year };
}

function emptyBucket(dateKey, date, letter, label, isToday) {
  return { dateKey, date, letter, label, isToday, count: 0, costUsd: 0, aiDurationMs: 0, tasks: [] };
}

function fillBuckets(tasks, buckets, keyOf) {
  const byKey = new Map(buckets.map((b) => [b.dateKey, b]));
  for (const task of tasks ?? []) {
    if (!task || task.completedAt == null) continue;
    const completed = new Date(task.completedAt);
    if (Number.isNaN(completed.getTime())) continue;
    const bucket = byKey.get(keyOf(completed));
    if (!bucket) continue;
    bucket.count += 1;
    bucket.costUsd += num(task.costUsd);
    bucket.aiDurationMs += num(task.aiDurationMs);
    bucket.tasks.push(task);
  }
  for (const bucket of buckets) {
    bucket.tasks.sort((a, b) => new Date(b.completedAt).getTime() - new Date(a.completedAt).getTime());
  }
  return buckets;
}

/**
 * Buckets completed tasks into the last 7 ISO weeks (Monday 00:00 local start),
 * oldest first; the last entry is the current week.
 */
export function bucketByIsoWeek(tasks, now = new Date()) {
  const monday = mondayOf(now);
  const buckets = [];
  for (let i = DAYS - 1; i >= 0; i--) {
    const date = new Date(monday.getFullYear(), monday.getMonth(), monday.getDate() - 7 * i);
    const { week, year } = isoWeekOf(date);
    buckets.push(emptyBucket(toDateKey(date), date, String(week), `Week ${week}, ${year}`, i === 0));
  }
  return fillBuckets(tasks, buckets, (d) => toDateKey(mondayOf(d)));
}

/**
 * Buckets completed tasks into the current local calendar month and the 6
 * before it, oldest first; the last entry is the current month.
 */
export function bucketByLocalMonth(tasks, now = new Date()) {
  const toMonthKey = (d) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}`;
  const buckets = [];
  for (let i = DAYS - 1; i >= 0; i--) {
    const date = new Date(now.getFullYear(), now.getMonth() - i, 1);
    buckets.push(
      emptyBucket(
        toMonthKey(date),
        date,
        MONTH_LETTERS[date.getMonth()],
        date.toLocaleDateString("en-GB", { month: "long", year: "numeric" }),
        i === 0,
      ),
    );
  }
  return fillBuckets(tasks, buckets, toMonthKey);
}

/**
 * Half-open range [from, to) of a bucket as UTC ISO strings, derived from the
 * bucket's local start date with local date arithmetic (DST safe).
 */
export function bucketRange(mode, bucket) {
  const y = bucket.date.getFullYear();
  const m = bucket.date.getMonth();
  const d = bucket.date.getDate();
  let to;
  if (mode === "months") to = new Date(y, m + 1, 1);
  else if (mode === "weeks") to = new Date(y, m, d + 7);
  else to = new Date(y, m, d + 1);
  const from = mode === "months" ? new Date(y, m, 1) : new Date(y, m, d);
  return { from: from.toISOString(), to: to.toISOString() };
}

const TITLE_MAX = 20;

/** Caps a task title to `max` characters (including the trailing ellipsis). */
export function truncateTitle(title, max = TITLE_MAX) {
  if (title == null) return "";
  const chars = Array.from(String(title));
  return chars.length > max ? `${chars.slice(0, max - 1).join("")}…` : chars.join("");
}
