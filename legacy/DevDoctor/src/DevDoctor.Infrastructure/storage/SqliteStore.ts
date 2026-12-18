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
  readonly kind: 'machine-scan' | 'project-check' | 'profile-check';
  readonly projectPath: string | null;
  readonly projectName: string | null;
  readonly ready: boolean | null;
  readonly summary: string;
  readonly payloadJson: string;
}

export interface InstallationHistoryEntry {
  readonly id: string;
  readonly executedAt: string;
  readonly planId: string;
  readonly actionId: string;
  readonly toolId: string;
  readonly packageId: string;
  readonly targetVersion: string;
  readonly status: 'verified' | 'failed' | 'cancelled' | 'inconclusive';
  readonly summary: string;
  readonly logsJson: string;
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
      CREATE TABLE IF NOT EXISTS installation_history (
        id TEXT PRIMARY KEY,
        executed_at TEXT NOT NULL,
        plan_id TEXT NOT NULL,
        action_id TEXT NOT NULL,
        tool_id TEXT NOT NULL,
        package_id TEXT NOT NULL,
        target_version TEXT NOT NULL,
        status TEXT NOT NULL,
        summary TEXT NOT NULL,
        logs_json TEXT NOT NULL
      );
      CREATE TABLE IF NOT EXISTS custom_profiles (
        id TEXT PRIMARY KEY,
        name TEXT NOT NULL,
        description TEXT NOT NULL,
        payload_json TEXT NOT NULL,
        updated_at TEXT NOT NULL
      );
      CREATE TABLE IF NOT EXISTS package_metadata_cache (
        cache_key TEXT PRIMARY KEY,
        ecosystem TEXT NOT NULL,
        package_name TEXT NOT NULL,
        payload_json TEXT NOT NULL,
        fetched_at TEXT NOT NULL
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
      kind: 'machine-scan' | 'project-check' | 'profile-check';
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

  insertInstallation(entry: InstallationHistoryEntry): void {
    const stmt = this.db.prepare(`
      INSERT INTO installation_history (
        id, executed_at, plan_id, action_id, tool_id, package_id, target_version, status, summary, logs_json
      ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
    `);
    stmt.run(
      entry.id,
      entry.executedAt,
      entry.planId,
      entry.actionId,
      entry.toolId,
      entry.packageId,
      entry.targetVersion,
      entry.status,
      entry.summary,
      entry.logsJson,
    );
  }

  listInstallations(limit = 25): InstallationHistoryEntry[] {
    const safeLimit = Math.max(1, Math.min(100, Math.floor(limit)));
    const stmt = this.db.prepare(`
      SELECT id, executed_at, plan_id, action_id, tool_id, package_id, target_version, status, summary, logs_json
      FROM installation_history
      ORDER BY executed_at DESC
      LIMIT ?
    `);
    const rows = stmt.all(safeLimit) as Array<{
      id: string;
      executed_at: string;
      plan_id: string;
      action_id: string;
      tool_id: string;
      package_id: string;
      target_version: string;
      status: 'verified' | 'failed' | 'cancelled' | 'inconclusive';
      summary: string;
      logs_json: string;
    }>;

    return rows.map((row) => ({
      id: row.id,
      executedAt: row.executed_at,
      planId: row.plan_id,
      actionId: row.action_id,
      toolId: row.tool_id,
      packageId: row.package_id,
      targetVersion: row.target_version,
      status: row.status,
      summary: row.summary,
      logsJson: row.logs_json,
    }));
  }

  saveProfile(id: string, name: string, description: string, payloadJson: string, updatedAt: string): void {
    const stmt = this.db.prepare(`
      INSERT INTO custom_profiles (id, name, description, payload_json, updated_at)
      VALUES (?, ?, ?, ?, ?)
      ON CONFLICT(id) DO UPDATE SET
        name = excluded.name,
        description = excluded.description,
        payload_json = excluded.payload_json,
        updated_at = excluded.updated_at
    `);
    stmt.run(id, name, description, payloadJson, updatedAt);
  }

  listProfiles(): Array<{id: string; name: string; description: string; payloadJson: string; updatedAt: string}> {
    const stmt = this.db.prepare(`
      SELECT id, name, description, payload_json, updated_at
      FROM custom_profiles
      ORDER BY name ASC
    `);
    const rows = stmt.all() as Array<{
      id: string;
      name: string;
      description: string;
      payload_json: string;
      updated_at: string;
    }>;
    return rows.map((r) => ({
      id: r.id,
      name: r.name,
      description: r.description,
      payloadJson: r.payload_json,
      updatedAt: r.updated_at,
    }));
  }

  savePackageMetadataCache(
    cacheKey: string,
    ecosystem: string,
    packageName: string,
    payloadJson: string,
    fetchedAt: string,
  ): void {
    const stmt = this.db.prepare(`
      INSERT INTO package_metadata_cache (cache_key, ecosystem, package_name, payload_json, fetched_at)
      VALUES (?, ?, ?, ?, ?)
      ON CONFLICT(cache_key) DO UPDATE SET
        payload_json = excluded.payload_json,
        fetched_at = excluded.fetched_at
    `);
    stmt.run(cacheKey, ecosystem, packageName, payloadJson, fetchedAt);
  }

  getPackageMetadataCache(
    cacheKey: string,
  ): {cacheKey: string; ecosystem: string; packageName: string; payloadJson: string; fetchedAt: string} | null {
    const stmt = this.db.prepare(`
      SELECT cache_key, ecosystem, package_name, payload_json, fetched_at
      FROM package_metadata_cache
      WHERE cache_key = ?
    `);
    const row = stmt.get(cacheKey) as
      | {cache_key: string; ecosystem: string; package_name: string; payload_json: string; fetched_at: string}
      | undefined;
    if (!row) {
      return null;
    }
    return {
      cacheKey: row.cache_key,
      ecosystem: row.ecosystem,
      packageName: row.package_name,
      payloadJson: row.payload_json,
      fetchedAt: row.fetched_at,
    };
  }

  close(): void {
    this.db.close();
  }
}
