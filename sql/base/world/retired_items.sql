-- Items the client still holds and the game no longer gives (Agents/docs/dev/drop-data-schema.md).
CREATE TABLE retired_items (
    item_id TEXT PRIMARY KEY,
    reason TEXT NOT NULL
) STRICT;
