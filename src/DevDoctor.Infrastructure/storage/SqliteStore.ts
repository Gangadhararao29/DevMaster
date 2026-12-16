import {mkdirSync} from 'node:fs';
import path from 'node:path';
import {DatabaseSync} from 'node:sqlite';

export interface CachedFeedRecord {
  readonly toolId: string;
  readonly payloadJson: string;
  readonly fetchedAt: string;
}

export interface ScanHistoryEntry {
  readonly id: string;
  readonly scannedAt: string;
  readonly kind: 'machine-scan' | 'project-check';
  readonly projectPath: string | null;
  readonly projectName: string | null;
  readonly ready: boolean | null;
  readonly summary: string;
  readonly payloadJson: string;
}

export class SqliteStore {
  private readonly db: DatabaseSync;

  constructor(dbPath: string) {
    if (dbPath !== ':memory:') {
      mkdirSync(path.dirname(dbPath), {recursive: true});
    }
    this.db = new DatabaseSync(dbPath);
    this.db.exec(`
      CREATE TABLE IF NOT EXISTS feed_cache (
        tool_id TEXT PRIMARY KEY,
        payload_json TEXT NOT NULL,
        fetched_at TEXT NOT NULL
      );
      CREATE TABLE IF NOT EXISTS scan_history (
        id TEXT PRIMARY KEY,
        scanned_at TEXT NOT NULL,
        kind TEXT NOT NULL,
        project_path TEXT,
        project_name TEXT,
        ready INTEGER,
        summary TEXT NOT NULL,
        payload_json TEXT NOT NULL
      );
    `);
  }

  saveFeedCache(toolId: string, payloadJson: string, fetchedAt: string): void {
    const stmt = this.db.prepare(`
      INSERT INTO feed_cache (tool_id, payload_json, fetched_at)
      VALUES (?, ?, ?)
      ON CONFLICT(tool_id) DO UPDATE SET
        payload_json = excluded.payload_json,
        fetched_at = excluded.fetched_at
    `);
    stmt.run(toolId, payloadJson, fetchedAt);
  }

  getFeedCache(toolId: string): CachedFeedRecord | null {
    const stmt = this.db.prepare(`
      SELECT tool_id, payload_json, fetched_at
      FROM feed_cache
      WHERE tool_id = ?
    `);
    const row = stmt.get(toolId) as
      | {tool_id: string; payload_json: string; fetched_at: string}
      | undefined;
    if (!row) {
      return null;
    }
    return {
      toolId: row.tool_id,
      payloadJson: row.payload_json,
      fetchedAt: row.fetched_at,
    };
  }

  insertHistory(entry: ScanHistoryEntry): void {
    const stmt = this.db.prepare(`
      INSERT INTO scan_history (
        id, scanned_at, kind, project_path, project_name, ready, summary, payload_json
      ) VALUES (?, ?, ?, ?, ?, ?, ?, ?)
    `);
    stmt.run(
      entry.id,
      entry.scannedAt,
      entry.kind,
      entry.projectPath,
      entry.projectName,
      entry.ready === null ? null : entry.ready ? 1 : 0,
      entry.summary,
      entry.payloadJson,
    );
  }

  listHistory(limit = 25): ScanHistoryEntry[] {
    const safeLimit = Math.max(1, Math.min(100, Math.floor(limit)));
    const stmt = this.db.prepare(`
      SELECT id, scanned_at, kind, project_path, project_name, ready, summary, payload_json
      FROM scan_history
      ORDER BY scanned_at DESC
      LIMIT ?
    `);
    const rows = stmt.all(safeLimit) as Array<{
      id: string;
      scanned_at: string;
      kind: 'machine-scan' | 'project-check';
      project_path: string | null;
      project_name: string | null;
      ready: number | null;
      summary: string;
      payload_json: string;
    }>;

    return rows.map((row) => ({
      id: row.id,
      scannedAt: row.scanned_at,
      kind: row.kind,
      projectPath: row.project_path,
      projectName: row.project_name,
      ready: row.ready === null ? null : row.ready === 1,
      summary: row.summary,
      payloadJson: row.payload_json,
    }));
  }

  close(): void {
    this.db.close();
  }
}
