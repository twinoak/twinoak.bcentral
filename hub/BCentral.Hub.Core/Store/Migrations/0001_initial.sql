-- 0001: the hub's store (P4-02). Hand-written SQL, applied once by the Migrator.
--
-- Tenancy from the first migration: association_id on every table that holds a tenant's data,
-- as the first column of its primary key, and every statement in Sql.cs filters on it (a test
-- greps for it). Keys are per tenant on purpose: an id another association holds is simply
-- unknown here (sync-protocol.md, "Another association's … id is simply unknown to this
-- tenant"), so nothing one tenant stores can collide with, or be read off, another's. meta
-- and schema_migrations are the hub's own.
--
-- Entries are rows that are never updated or deleted. The object as received is the `json`
-- column; the other columns are copies of its fields for indexing. Timestamps in sort columns
-- are the normalised UTC spelling (Timestamps.Sortable), the JSON keeps the writer's.

CREATE TABLE meta (
  key TEXT PRIMARY KEY,
  value TEXT NOT NULL
);

CREATE TABLE entries (
  association_id TEXT NOT NULL,
  id TEXT NOT NULL,
  device_id TEXT NOT NULL,
  device_seq INTEGER NOT NULL,
  incident_id TEXT NOT NULL,
  type TEXT NOT NULL,
  timestamp TEXT NOT NULL,
  refers_to TEXT,
  counterparty_id TEXT,
  dedupe_key TEXT,
  json TEXT NOT NULL,
  PRIMARY KEY (association_id, id),
  UNIQUE (association_id, device_id, device_seq)
);
CREATE INDEX entries_by_incident ON entries (association_id, incident_id);
CREATE INDEX entries_by_type ON entries (association_id, type);
CREATE INDEX entries_by_refers_to ON entries (association_id, refers_to);
CREATE INDEX entries_by_dedupe_key ON entries (association_id, dedupe_key);
CREATE INDEX entries_by_counterparty ON entries (association_id, counterparty_id);
CREATE INDEX entries_by_device ON entries (association_id, device_id, device_seq);

-- The two mutable journal shapes: replaced whole by the newest updatedAt (sync-protocol.md).
CREATE TABLE incidents (
  association_id TEXT NOT NULL,
  id TEXT NOT NULL,
  updated_at TEXT NOT NULL,
  drill INTEGER NOT NULL,
  json TEXT NOT NULL,
  PRIMARY KEY (association_id, id)
);
CREATE INDEX incidents_by_updated_at ON incidents (association_id, updated_at, id);

-- The register is master data: the association's radios and contacts, no incident scope.
CREATE TABLE register (
  association_id TEXT NOT NULL,
  id TEXT NOT NULL,
  public_key TEXT,
  street TEXT,
  updated_at TEXT NOT NULL,
  json TEXT NOT NULL,
  PRIMARY KEY (association_id, id)
);
CREATE INDEX register_by_public_key ON register (association_id, public_key);
CREATE INDEX register_by_street ON register (association_id, street);
CREATE INDEX register_by_updated_at ON register (association_id, updated_at, id);

-- Enrolled devices (tenant data, synced between hubs; P4-03 fills the rows).
CREATE TABLE devices (
  association_id TEXT NOT NULL,
  device_id TEXT NOT NULL,
  role TEXT NOT NULL,
  revoked INTEGER NOT NULL DEFAULT 0,
  updated_at TEXT NOT NULL,
  json TEXT NOT NULL,
  PRIMARY KEY (association_id, device_id)
);
CREATE INDEX devices_by_updated_at ON devices (association_id, updated_at, device_id);

-- Server-side sessions, keyed by device, per hub (P4-03).
CREATE TABLE sessions (
  association_id TEXT NOT NULL,
  id TEXT NOT NULL,
  device_id TEXT NOT NULL,
  created_at TEXT NOT NULL,
  expires_at TEXT NOT NULL,
  json TEXT NOT NULL,
  PRIMARY KEY (association_id, id)
);
CREATE INDEX sessions_by_device ON sessions (association_id, device_id);

-- Paired hubs (P4-03 CRUD, P4-12 scheduler).
CREATE TABLE peers (
  association_id TEXT NOT NULL,
  id TEXT NOT NULL,
  hub_id TEXT NOT NULL,
  url TEXT NOT NULL,
  updated_at TEXT NOT NULL,
  json TEXT NOT NULL,
  PRIMARY KEY (association_id, id)
);

-- Journal-independent audit rows of this hub (P4-03).
CREATE TABLE audit (
  association_id TEXT NOT NULL,
  id TEXT NOT NULL,
  at TEXT NOT NULL,
  event TEXT NOT NULL,
  device_id TEXT,
  voucher_device_id TEXT,
  role TEXT,
  ip TEXT,
  detail TEXT,
  PRIMARY KEY (association_id, id)
);
CREATE INDEX audit_by_time ON audit (association_id, at, id);
