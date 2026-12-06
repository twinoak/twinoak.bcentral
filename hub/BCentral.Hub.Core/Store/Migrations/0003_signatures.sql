-- 0003: signed entries (P4-16). The hub verifies every incoming entry's signature from now on;
-- an unsigned entry is refused once the association's require_signatures flag is on. The flag is
-- on for every association that exists (the data written before this task was unsigned and
-- stays as it is; only new entries are judged), and the insert of a new association sets it on
-- (Sql.AssociationInsertIfMissing). SQLite cannot change a column's default, so the insert
-- names the value.
UPDATE associations SET require_signatures = 1;
