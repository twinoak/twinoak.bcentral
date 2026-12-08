-- P5-10 (docs/open-questions.md 3.9): a staff invitation may name the device it lets back in.
-- Only a code that names a device re-enrols it under its id with a new key; a code minted
-- without one enrols a new device and nothing else. Null: no device named (every pairing code,
-- and every invitation minted for a newcomer).

ALTER TABLE invitations ADD COLUMN for_device_id TEXT;
