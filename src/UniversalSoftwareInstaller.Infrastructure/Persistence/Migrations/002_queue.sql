ALTER TABLE queue_items ADD COLUMN installer_sha256 TEXT;
ALTER TABLE queue_items ADD COLUMN installer_url TEXT;
ALTER TABLE installation_attempts
    ADD COLUMN already_installed INTEGER NOT NULL DEFAULT 0 CHECK (already_installed IN (0, 1));
