-- Credential-free base roles and permissions. Does not create a user.
BEGIN;
INSERT INTO roles (id, code, name, is_system_role) VALUES
 ('00000000-0000-0000-0000-000000000001','SUPER_ADMIN','Super Administrator',true),
 ('00000000-0000-0000-0000-000000000002','ADMIN','Administrator',true),
 ('00000000-0000-0000-0000-000000000003','STAFF','Staff Member',true)
ON CONFLICT (code) DO NOTHING;

INSERT INTO permissions (id, code, module, action, description)
SELECT gen_random_uuid(), code, module, action, description FROM (VALUES
 ('users:read','Users','read','View users'), ('users:write','Users','write','Manage users'),
 ('users:delete','Users','delete','Deactivate users'), ('roles:read','Roles','read','View roles'),
 ('roles:write','Roles','write','Manage roles'), ('devices:read','Devices','read','View devices'),
 ('devices:approve','Devices','approve','Approve devices'), ('devices:reject','Devices','reject','Reject devices'),
 ('devices:revoke','Devices','revoke','Revoke devices'), ('commands:dispatch','Commands','dispatch','Dispatch commands'),
 ('commands:read','Commands','read','View commands'), ('logs:read','Logs','read','View logs'),
 ('settings:read','Settings','read','View settings'), ('settings:write','Settings','write','Manage settings'),
 ('dashboard:read','Dashboard','read','View dashboard')
) AS p(code,module,action,description) ON CONFLICT (code) DO NOTHING;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.id, p.id FROM roles r CROSS JOIN permissions p
WHERE r.code = 'SUPER_ADMIN' OR (r.code = 'ADMIN' AND p.code NOT IN ('settings:write','users:delete'))
   OR (r.code = 'STAFF' AND p.action = 'read')
ON CONFLICT (role_id, permission_id) DO NOTHING;
COMMIT;
