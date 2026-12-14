import { hmac } from "./crypto.ts";
import { type Env, today, secondsToMidnight } from "./env.ts";
import { HttpError } from "./http.ts";

export const LIMITS = {
  tokensPerIp: 3,
  sessionsPerIp: 50,
  sessionsPerToken: 20,
  releasesPerIp: 200,
  priceFetchesPerIp: 600,
};

export async function ipKey(env: Env, request: Request): Promise<string> {
  const ip = request.headers.get("cf-connecting-ip") ?? "local";
  return hmac(`${env.RATE_SECRET ?? "local-development"}:${today()}`, ip);
}

export async function take(env: Env, kind: string, key: string, limit: number, amount = 1): Promise<void> {
  const row = await env.DB.prepare(
    "INSERT INTO rate_limits (key, day, count) VALUES (?1, ?2, ?3) ON CONFLICT (key, day) DO UPDATE SET count = count + ?3 RETURNING count",
  ).bind(`${kind}:${key}`, today(), amount).first<{ count: number }>();
  if ((row?.count ?? 0) > limit)
    throw new HttpError(429, "rate_limited", "Too many requests today. Try again tomorrow.", { "retry-after": String(secondsToMidnight()) });
}
