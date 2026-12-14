import { aggregate, housekeeping } from "./aggregate.ts";
import { classify } from "./classes.ts";
import { deleteContributor, deleteSession, issueToken, listSessions } from "./contributors.ts";
import type { Env } from "./env.ts";
import { nightly, routes } from "./extensions.ts";
import { errorResponse, HttpError, json, SCHEMA } from "./http.ts";
import { predictions } from "./predictions.ts";
import { resolveReleases } from "./releases.ts";
import { submitSession } from "./sessions.ts";

async function runNightly(env: Env): Promise<void> {
  for (const job of nightly) await job(env);
}

async function route(request: Request, env: Env, ctx?: ExecutionContext): Promise<Response> {
  const url = new URL(request.url);
  const path = url.pathname.replace(/\/+$/, "");
  const method = request.method;
  if (!path.startsWith("/v1/")) throw new HttpError(404, "not_found", "Unknown path.");
  if (path === "/v1/health" && method === "GET") return json({ ok: true, schema: SCHEMA });
  if (request.headers.get("x-zs5-schema") !== String(SCHEMA))
    throw new HttpError(426, "upgrade_required", `This server speaks schema ${SCHEMA}. Update Zerk Sense 5.`);

  if (path === "/v1/contributor/token" && method === "POST") return issueToken(request, env);
  if (path === "/v1/contributor/sessions" && method === "GET") return listSessions(request, env);
  if (path === "/v1/contributor" && method === "DELETE") return deleteContributor(request, env);
  const one = /^\/v1\/contributor\/sessions\/(\d{1,15})$/.exec(path);
  if (one && method === "DELETE") return deleteSession(request, env, Number(one[1]));
  if (path === "/v1/sessions" && method === "POST") return submitSession(request, env);
  if (path === "/v1/releases/resolve" && method === "POST") return resolveReleases(request, env);
  if (path === "/v1/predictions" && method === "GET") return predictions(request, env, ctx);
  for (const extra of routes) {
    const response = extra(request, env, path, method);
    if (response) return response;
  }
  throw new HttpError(404, "not_found", "Unknown path.");
}

export default {
  async fetch(request: Request, env: Env, ctx?: ExecutionContext): Promise<Response> {
    try {
      return await route(request, env, ctx);
    } catch (e) {
      if (e instanceof HttpError) return errorResponse(e);
      console.error(e);
      return errorResponse(new HttpError(500, "server_error", "Something went wrong on the server."));
    }
  },

  async scheduled(event: ScheduledController, env: Env, ctx: ExecutionContext): Promise<void> {
    if (event.cron === "17 3 * * *") ctx.waitUntil(housekeeping(env).then(() => runNightly(env)).then(() => classify(env.DB)).then(() => aggregate(env)));
    else ctx.waitUntil(aggregate(env));
  },
} satisfies ExportedHandler<Env>;
