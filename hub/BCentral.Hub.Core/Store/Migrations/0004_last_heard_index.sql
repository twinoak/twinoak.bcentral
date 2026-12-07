-- P5-04: the companion's contact table is filled by priority — the register entries assigned to
-- open points, then the most recently heard. "Last heard" is the newest message_in per
-- counterparty; this index answers it without reading the journal (Sql.EntriesNewestPerCounterparty).

CREATE INDEX entries_by_type_counterparty ON entries (association_id, type, counterparty_id, timestamp);
