using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261209180000_HumanSecurityRevision")]
public sealed class HumanSecurityRevision : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider != "Npgsql.EntityFrameworkCore.PostgreSQL")
            throw new NotSupportedException("Human security revisions require PostgreSQL.");

        migrationBuilder.Sql("""
            ALTER TABLE users
                ADD COLUMN IF NOT EXISTS security_revision bigint NOT NULL DEFAULT 1;

            CREATE OR REPLACE FUNCTION gcms_users_advance_security_revision()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF current_setting('gcms.security_rev_bump', true) = '1' THEN
                    NEW.security_revision := OLD.security_revision + 1;
                ELSIF NEW.is_active IS DISTINCT FROM OLD.is_active THEN
                    NEW.security_revision := OLD.security_revision + 1;
                ELSE
                    NEW.security_revision := OLD.security_revision;
                END IF;
                RETURN NEW;
            END;
            $$;

            CREATE OR REPLACE FUNCTION gcms_bump_users_security_revision(target_user_ids uuid[])
            RETURNS void
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF target_user_ids IS NULL OR cardinality(target_user_ids) = 0 THEN
                    RETURN;
                END IF;

                PERFORM set_config('gcms.security_rev_bump', '1', true);
                UPDATE users
                SET security_revision = security_revision + 1
                WHERE id = ANY (target_user_ids);
                PERFORM set_config('gcms.security_rev_bump', '0', true);
            EXCEPTION
                WHEN OTHERS THEN
                    PERFORM set_config('gcms.security_rev_bump', '0', true);
                    RAISE;
            END;
            $$;

            CREATE OR REPLACE FUNCTION gcms_user_roles_advance_security_revision()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                affected_ids uuid[];
            BEGIN
                IF TG_OP = 'INSERT' THEN
                    affected_ids := ARRAY[NEW.user_id];
                ELSIF TG_OP = 'DELETE' THEN
                    affected_ids := ARRAY[OLD.user_id];
                ELSE
                    IF NEW.user_id = OLD.user_id THEN
                        affected_ids := ARRAY[NEW.user_id];
                    ELSE
                        affected_ids := ARRAY[OLD.user_id, NEW.user_id];
                    END IF;
                END IF;

                PERFORM gcms_bump_users_security_revision(affected_ids);
                RETURN NULL;
            END;
            $$;

            CREATE OR REPLACE FUNCTION gcms_role_permissions_advance_security_revision()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                affected_ids uuid[];
            BEGIN
                SELECT ARRAY_AGG(DISTINCT ur.user_id)
                INTO affected_ids
                FROM user_roles ur
                WHERE (TG_OP IN ('INSERT', 'UPDATE') AND ur.role_id = NEW.role_id)
                   OR (TG_OP IN ('DELETE', 'UPDATE') AND ur.role_id = OLD.role_id);

                PERFORM gcms_bump_users_security_revision(affected_ids);
                RETURN NULL;
            END;
            $$;

            CREATE OR REPLACE FUNCTION gcms_roles_advance_security_revision()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                affected_ids uuid[];
            BEGIN
                IF NEW.code IS NOT DISTINCT FROM OLD.code THEN
                    RETURN NULL;
                END IF;

                SELECT ARRAY_AGG(DISTINCT ur.user_id)
                INTO affected_ids
                FROM user_roles ur
                WHERE ur.role_id = NEW.id;

                PERFORM gcms_bump_users_security_revision(affected_ids);
                RETURN NULL;
            END;
            $$;

            DROP TRIGGER IF EXISTS trg_users_advance_security_revision ON users;
            CREATE TRIGGER trg_users_advance_security_revision
                BEFORE UPDATE ON users
                FOR EACH ROW
                EXECUTE FUNCTION gcms_users_advance_security_revision();

            DROP TRIGGER IF EXISTS trg_user_roles_advance_security_revision ON user_roles;
            CREATE TRIGGER trg_user_roles_advance_security_revision
                AFTER INSERT OR UPDATE OR DELETE ON user_roles
                FOR EACH ROW
                EXECUTE FUNCTION gcms_user_roles_advance_security_revision();

            DROP TRIGGER IF EXISTS trg_role_permissions_advance_security_revision ON role_permissions;
            CREATE TRIGGER trg_role_permissions_advance_security_revision
                AFTER INSERT OR UPDATE OR DELETE ON role_permissions
                FOR EACH ROW
                EXECUTE FUNCTION gcms_role_permissions_advance_security_revision();

            DROP TRIGGER IF EXISTS trg_roles_advance_security_revision ON roles;
            CREATE TRIGGER trg_roles_advance_security_revision
                AFTER UPDATE ON roles
                FOR EACH ROW
                EXECUTE FUNCTION gcms_roles_advance_security_revision();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider != "Npgsql.EntityFrameworkCore.PostgreSQL")
            throw new NotSupportedException("Human security revisions require PostgreSQL.");

        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS trg_roles_advance_security_revision ON roles;
            DROP TRIGGER IF EXISTS trg_role_permissions_advance_security_revision ON role_permissions;
            DROP TRIGGER IF EXISTS trg_user_roles_advance_security_revision ON user_roles;
            DROP TRIGGER IF EXISTS trg_users_advance_security_revision ON users;

            DROP FUNCTION IF EXISTS gcms_roles_advance_security_revision();
            DROP FUNCTION IF EXISTS gcms_role_permissions_advance_security_revision();
            DROP FUNCTION IF EXISTS gcms_user_roles_advance_security_revision();
            DROP FUNCTION IF EXISTS gcms_bump_users_security_revision(uuid[]);
            DROP FUNCTION IF EXISTS gcms_users_advance_security_revision();

            ALTER TABLE users
                DROP COLUMN IF EXISTS security_revision;
            """);
    }
}
