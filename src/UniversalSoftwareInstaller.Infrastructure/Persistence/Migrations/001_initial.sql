CREATE TABLE preferences (
    key TEXT PRIMARY KEY NOT NULL,
    value TEXT NOT NULL,
    updated_at_utc TEXT NOT NULL
);

CREATE TABLE profiles (
    id TEXT PRIMARY KEY NOT NULL,
    name TEXT NOT NULL UNIQUE COLLATE NOCASE,
    description TEXT NOT NULL DEFAULT '',
    created_at_utc TEXT NOT NULL,
    updated_at_utc TEXT NOT NULL
);

CREATE TABLE profile_items (
    profile_id TEXT NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    position INTEGER NOT NULL CHECK (position >= 0),
    category TEXT NOT NULL,
    display_name TEXT NOT NULL,
    provider TEXT,
    package_id TEXT,
    CHECK ((provider IS NULL) = (package_id IS NULL)),
    PRIMARY KEY (profile_id, position)
);

CREATE TABLE queue_items (
    id TEXT PRIMARY KEY NOT NULL,
    position INTEGER NOT NULL CHECK (position >= 0),
    provider TEXT NOT NULL COLLATE NOCASE,
    source_id TEXT NOT NULL COLLATE NOCASE,
    package_id TEXT NOT NULL COLLATE NOCASE,
    display_name TEXT NOT NULL,
    publisher TEXT NOT NULL,
    version TEXT,
    architecture TEXT,
    install_mode TEXT NOT NULL CHECK (install_mode IN ('Default', 'Interactive', 'Silent')),
    status TEXT NOT NULL CHECK (status IN ('Waiting', 'Downloading', 'Verifying', 'Installing', 'Completed', 'Failed', 'Cancelled')),
    is_selected INTEGER NOT NULL DEFAULT 1 CHECK (is_selected IN (0, 1)),
    added_at_utc TEXT NOT NULL,
    UNIQUE (provider, source_id, package_id)
);

CREATE TABLE installation_attempts (
    id TEXT PRIMARY KEY NOT NULL,
    queue_item_id TEXT REFERENCES queue_items(id) ON DELETE SET NULL,
    provider TEXT NOT NULL COLLATE NOCASE,
    source_id TEXT NOT NULL COLLATE NOCASE,
    package_id TEXT NOT NULL COLLATE NOCASE,
    display_name TEXT NOT NULL,
    publisher TEXT NOT NULL,
    version TEXT,
    status TEXT NOT NULL CHECK (status IN ('Downloading', 'Verifying', 'Installing', 'Completed', 'Failed', 'Cancelled')),
    started_at_utc TEXT NOT NULL,
    finished_at_utc TEXT,
    exit_code INTEGER,
    message TEXT,
    CHECK ((status IN ('Completed', 'Failed', 'Cancelled')) = (finished_at_utc IS NOT NULL))
);

CREATE TABLE downloads (
    id TEXT PRIMARY KEY NOT NULL,
    attempt_id TEXT REFERENCES installation_attempts(id) ON DELETE SET NULL,
    source_url TEXT NOT NULL,
    cache_key TEXT,
    local_path TEXT,
    expected_sha256 TEXT,
    actual_sha256 TEXT,
    bytes_received INTEGER NOT NULL DEFAULT 0 CHECK (bytes_received >= 0),
    total_bytes INTEGER CHECK (total_bytes >= 0),
    status TEXT NOT NULL CHECK (status IN ('Downloading', 'Completed', 'Failed', 'Cancelled')),
    retained INTEGER NOT NULL DEFAULT 0 CHECK (retained IN (0, 1)),
    started_at_utc TEXT NOT NULL,
    finished_at_utc TEXT,
    message TEXT,
    CHECK ((status <> 'Downloading') = (finished_at_utc IS NOT NULL))
);

CREATE TABLE source_configurations (
    id TEXT PRIMARY KEY NOT NULL COLLATE NOCASE,
    provider TEXT NOT NULL COLLATE NOCASE,
    display_name TEXT NOT NULL,
    endpoint TEXT,
    enabled INTEGER NOT NULL DEFAULT 1 CHECK (enabled IN (0, 1)),
    updated_at_utc TEXT NOT NULL
);

CREATE INDEX queue_position ON queue_items(position);
CREATE INDEX attempt_history ON installation_attempts(status, finished_at_utc DESC);
CREATE INDEX attempt_package ON installation_attempts(provider, source_id, package_id);
CREATE INDEX attempt_queue_item ON installation_attempts(queue_item_id);
CREATE INDEX download_attempt ON downloads(attempt_id);
CREATE INDEX download_cache ON downloads(cache_key);

INSERT INTO profiles (id, name, description, created_at_utc, updated_at_utc)
VALUES ('windows-fresh-install', 'Windows Fresh Install',
        'A starter collection for rebuilding your everyday Windows setup.',
        strftime('%Y-%m-%dT%H:%M:%fZ', 'now'), strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));

INSERT INTO profile_items (profile_id, position, category, display_name)
VALUES
    ('windows-fresh-install', 0, 'Development', 'Visual Studio Code'),
    ('windows-fresh-install', 1, 'Development', 'Git'),
    ('windows-fresh-install', 2, 'Development', 'Python'),
    ('windows-fresh-install', 3, 'Development', 'Node.js'),
    ('windows-fresh-install', 4, 'Gaming', 'Steam'),
    ('windows-fresh-install', 5, 'Gaming', 'Discord'),
    ('windows-fresh-install', 6, 'Gaming', 'MSI Afterburner'),
    ('windows-fresh-install', 7, 'Internet', 'Google Chrome'),
    ('windows-fresh-install', 8, 'Internet', 'Mozilla Firefox'),
    ('windows-fresh-install', 9, 'Utilities', '7-Zip'),
    ('windows-fresh-install', 10, 'Utilities', 'VLC'),
    ('windows-fresh-install', 11, 'Utilities', 'Rufus'),
    ('windows-fresh-install', 12, 'Utilities', 'ShareX');
