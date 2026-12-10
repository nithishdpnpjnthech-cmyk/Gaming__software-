-- Explicit operator action after confirming the database, schema, role and
-- approved migration window. Invoke psql with ON_ERROR_STOP and identifier
-- variables, for example: -v schema_name=public -v app_role=gcms_app.
-- No database/schema CREATE, ownership or administrative privileges are added.
GRANT SELECT, INSERT, UPDATE ON TABLE :"schema_name".device_session_revisions TO :"app_role";
