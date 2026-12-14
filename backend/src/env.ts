export interface Env {
  DB: D1Database;
  RATE_SECRET?: string;
  DAILY_SESSION_BUDGET?: string;
  GGDEALS_KEY?: string;
}

export const DAY = 86400;

export function now(): number {
  return Math.floor(Date.now() / 1000);
}

export function today(at = now()): number {
  return Math.floor(at / DAY);
}

export function secondsToMidnight(at = now()): number {
  return (today(at) + 1) * DAY - at;
}
