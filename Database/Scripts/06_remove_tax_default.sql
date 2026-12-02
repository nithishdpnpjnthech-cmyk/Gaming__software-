-- Non-destructive: preserve existing snapshots and require an explicit rate on new sessions.
ALTER TABLE gaming_sessions ALTER COLUMN gst_percentage_snapshot DROP DEFAULT;
