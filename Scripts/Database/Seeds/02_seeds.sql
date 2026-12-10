-- Gaming Cafe Management System - Seeds
BEGIN;

-- Insert Roles
INSERT INTO roles (id, code, name, is_system_role) VALUES
    ('00000000-0000-0000-0000-000000000001', 'SUPER_ADMIN', 'Super Administrator', true),
    ('00000000-0000-0000-0000-000000000002', 'ADMIN', 'Administrator', true),
    ('00000000-0000-0000-0000-000000000003', 'STAFF', 'Staff Member', true)
ON CONFLICT (code) DO NOTHING;

-- Insert Permissions
INSERT INTO permissions (id, code, module, action, description) VALUES
    ('10000000-0000-0000-0000-000000000001', 'users:read', 'Users', 'read', 'View users list and details'),
    ('10000000-0000-0000-0000-000000000002', 'users:write', 'Users', 'write', 'Create and edit users'),
    ('10000000-0000-0000-0000-000000000003', 'users:delete', 'Users', 'delete', 'Deactivate or remove users'),
    ('10000000-0000-0000-0000-000000000004', 'roles:read', 'Roles', 'read', 'View roles and permissions'),
    ('10000000-0000-0000-0000-000000000005', 'roles:write', 'Roles', 'write', 'Manage roles and assignments'),
    ('10000000-0000-0000-0000-000000000006', 'devices:read', 'Devices', 'read', 'View devices and live status'),
    ('10000000-0000-0000-0000-000000000007', 'devices:approve', 'Devices', 'approve', 'Approve pending gaming PCs'),
    ('10000000-0000-0000-0000-000000000008', 'devices:reject', 'Devices', 'reject', 'Reject device enrollment'),
    ('10000000-0000-0000-0000-000000000009', 'devices:revoke', 'Devices', 'revoke', 'Revoke device credentials'),
    ('10000000-0000-0000-0000-000000000010', 'commands:dispatch', 'Commands', 'dispatch', 'Send remote commands to PCs'),
    ('10000000-0000-0000-0000-000000000011', 'commands:read', 'Commands', 'read', 'View command history and logs'),
    ('10000000-0000-0000-0000-000000000012', 'logs:read', 'Logs', 'read', 'View audit, security, and agent logs'),
    ('10000000-0000-0000-0000-000000000013', 'settings:read', 'Settings', 'read', 'View system settings'),
    ('10000000-0000-0000-0000-000000000014', 'settings:write', 'Settings', 'write', 'Modify system settings'),
    ('10000000-0000-0000-0000-000000000015', 'dashboard:read', 'Dashboard', 'read', 'View real-time dashboard telemetry')
ON CONFLICT (code) DO NOTHING;

-- Assign all permissions to SUPER_ADMIN
INSERT INTO role_permissions (role_id, permission_id)
SELECT '00000000-0000-0000-0000-000000000001', id FROM permissions
ON CONFLICT (role_id, permission_id) DO NOTHING;

-- Assign operational permissions to ADMIN
INSERT INTO role_permissions (role_id, permission_id)
SELECT '00000000-0000-0000-0000-000000000002', id FROM permissions
WHERE code NOT IN ('settings:write', 'users:delete')
ON CONFLICT (role_id, permission_id) DO NOTHING;

-- Assign read permissions to STAFF
INSERT INTO role_permissions (role_id, permission_id)
SELECT '00000000-0000-0000-0000-000000000003', id FROM permissions
WHERE action = 'read'
ON CONFLICT (role_id, permission_id) DO NOTHING;

-- Default Super Admin User (admin / Admin@12345)
-- BCrypt hash for 'Admin@12345'
INSERT INTO users (id, username, email, password_hash, is_active) VALUES
    ('00000000-0000-0000-0000-000000000100', 'admin', 'admin@gamingcafe.lan', '$2a$11$O2Gq5cXD4ndnr2WxIprdTuxaDwUTuX2wEx5stjmUvg3tSrgxvgmQq', true)
ON CONFLICT (username) DO NOTHING;

INSERT INTO user_roles (user_id, role_id) VALUES
    ('00000000-0000-0000-0000-000000000100', '00000000-0000-0000-0000-000000000001')
ON CONFLICT (user_id, role_id) DO NOTHING;

-- System Settings
INSERT INTO system_settings (setting_key, setting_value) VALUES
    ('heartbeat_interval_seconds', '5'::jsonb),
    ('heartbeat_timeout_seconds', '15'::jsonb),
    ('cafe_name', '"Elite Gaming Lounge"'::jsonb),
    ('max_pending_devices', '50'::jsonb),
    ('token_expiry_minutes', '60'::jsonb)
ON CONFLICT (setting_key) DO NOTHING;

COMMIT;
