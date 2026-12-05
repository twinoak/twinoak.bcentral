-- 0002: what the HTTP layer needs (P4-03). Same rules as 0001: association_id first in every
-- primary key of a tenant table, every statement filters on it (TenancyTests reads Sql.cs).
--
-- Three statements are hub-wide on purpose and are listed as such in Sql.HubWideStatements: a
-- login body names a device but no tenant, an enrol body names a code but no tenant, and the
-- CORS allowlist is every peer's origin. Each selects the tenant *by* the capability it is
-- given; nothing else crosses a tenant.

-- The association as a tenant: its two password hashes (bootstrapped from the environment on
-- first start, changed by POST /admin/password) and the signature flag P4-16 turns on.
CREATE TABLE associations (
  association_id TEXT NOT NULL,
  staff_password_hash TEXT,
  admin_password_hash TEXT,
  require_signatures INTEGER NOT NULL DEFAULT 0,
  created_at TEXT NOT NULL,
  updated_at TEXT NOT NULL,
  PRIMARY KEY (association_id)
);

-- Enrolment codes: a 6-digit staff invitation (5 minutes) or a 16-character hub pairing code
-- (24 hours). Single use; wrong guesses are counted hub-wide because an enrol body cannot name
-- a tenant; `name` is the box's short name for a pairing code.
CREATE TABLE invitations (
  association_id TEXT NOT NULL,
  id TEXT NOT NULL,
  code TEXT NOT NULL,
  role TEXT NOT NULL,
  name TEXT,
  voucher_device_id TEXT,
  created_at TEXT NOT NULL,
  expires_at TEXT NOT NULL,
  used_at TEXT,
  wrong_guesses INTEGER NOT NULL DEFAULT 0,
  dead INTEGER NOT NULL DEFAULT 0,
  PRIMARY KEY (association_id, id)
);
CREATE INDEX invitations_open ON invitations (used_at, dead, expires_at);

-- The device's public key as "x|y" (base64url), for the public_key_in_use check, and the hub's
-- own last-seen time, which is per hub and never synced (the Device shape's lastSeenAt).
ALTER TABLE devices ADD COLUMN public_key TEXT;
ALTER TABLE devices ADD COLUMN last_seen_at TEXT;
CREATE INDEX devices_by_public_key ON devices (association_id, public_key);

-- The event ring for GET /events: the hub-wide sequence (meta hub.eventSeq) with the tenant the
-- event belongs to, trimmed per tenant to the ring's size below the newest sequence.
CREATE TABLE events (
  association_id TEXT NOT NULL,
  seq INTEGER NOT NULL,
  event TEXT NOT NULL,
  at TEXT NOT NULL,
  data TEXT NOT NULL,
  PRIMARY KEY (association_id, seq)
);
