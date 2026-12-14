import type { Env } from "./env.ts";

export type Route = (request: Request, env: Env, path: string, method: string) => Promise<Response> | null;

export const routes: Route[] = [];

export const nightly: ((env: Env) => Promise<void>)[] = [];
