import { DatabaseSync, type StatementSync } from "node:sqlite";
import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";

type Value = string | number | null | bigint;

class Statement {
  readonly db: DatabaseSync;
  readonly sql: string;
  readonly params: Value[];

  constructor(db: DatabaseSync, sql: string, params: Value[] = []) {
    this.db = db;
    this.sql = sql;
    this.params = params;
  }

  bind(...params: unknown[]): Statement {
    if (params.length > 100) throw new Error("D1_ERROR: too many SQL variables");
    return new Statement(this.db, this.sql, params.map((p) => (p === undefined ? null : typeof p === "boolean" ? Number(p) : p as Value)));
  }

  prepared(): StatementSync {
    return this.db.prepare(this.sql);
  }

  async first<T>(column?: string): Promise<T | null> {
    const row = this.prepared().get(...this.params) as Record<string, unknown> | undefined;
    if (!row) return null;
    return (column ? row[column] : row) as T;
  }

  async all<T>(): Promise<{ results: T[]; success: true; meta: Record<string, number> }> {
    return { results: this.prepared().all(...this.params) as T[], success: true, meta: {} };
  }

  execute(): { results: unknown[]; success: true; meta: { changes: number; last_row_id: number } } {
    const statement = this.prepared();
    if (/\breturning\b/i.test(this.sql)) {
      const results = statement.all(...this.params);
      return { results, success: true, meta: { changes: results.length, last_row_id: 0 } };
    }
    const info = statement.run(...this.params);
    return { results: [], success: true, meta: { changes: Number(info.changes), last_row_id: Number(info.lastInsertRowid) } };
  }

  async run() {
    return this.execute();
  }
}

export class TestD1 {
  readonly db = new DatabaseSync(":memory:");

  constructor(migrations: string) {
    this.db.exec("PRAGMA foreign_keys = ON");
    for (const file of readdirSync(migrations).filter((f) => f.endsWith(".sql")).sort())
      this.db.exec(readFileSync(join(migrations, file), "utf8"));
  }

  prepare(sql: string): Statement {
    return new Statement(this.db, sql);
  }

  async batch(statements: Statement[]) {
    this.db.exec("BEGIN");
    try {
      const results = statements.map((s) => s.execute());
      this.db.exec("COMMIT");
      return results;
    } catch (e) {
      this.db.exec("ROLLBACK");
      throw e;
    }
  }

  async exec(sql: string) {
    this.db.exec(sql);
    return { count: 0, duration: 0 };
  }
}
