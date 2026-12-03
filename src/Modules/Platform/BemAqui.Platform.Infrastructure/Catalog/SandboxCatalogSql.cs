namespace BemAqui.Platform.Infrastructure.Catalog;

/// <summary>
/// Garantias da empresa de teste no banco do catálogo (INT-12a CA 1 e 5): a marca, a chave e o nome do banco não mudam depois do INSERT (para todo tenant); a
/// marca é a chave <c>sbx-</c>; o banco da empresa de teste é sempre derivado da chave; nela, cobrança real, ambiente fiscal e chave de webhook ficam
/// desligados e o e-mail do Proprietário é obrigatório; e ela tem um domínio só.
/// </summary>
public static class SandboxCatalogSql
{
    public const string GuardExistingKeys = """
        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM catalog.tenants WHERE key LIKE 'sbx-%') THEN
                RAISE EXCEPTION 'INT-12a: já existe tenant com chave sbx-. A chave sbx- é reservada à empresa de teste: renomeie esse tenant antes de migrar.';
            END IF;
        END
        $$;
        """;

    public const string Install = """
        ALTER TABLE catalog.tenants ADD CONSTRAINT ck_tenants_sandbox_key CHECK (is_sandbox = (key LIKE 'sbx-%'));
        ALTER TABLE catalog.tenants ADD CONSTRAINT ck_tenants_sandbox_db_name CHECK (NOT is_sandbox OR db_name = 'tenant_' || replace(key, '-', '_'));
        ALTER TABLE catalog.tenants ADD CONSTRAINT ck_tenants_sandbox_locks
            CHECK (NOT is_sandbox OR (NOT bank_production_allowed AND fiscal_environment_allowed = 'None' AND webhook_key IS NULL));
        ALTER TABLE catalog.tenants ADD CONSTRAINT ck_tenants_sandbox_owner CHECK (NOT is_sandbox OR sandbox_owner_email IS NOT NULL);

        CREATE OR REPLACE FUNCTION catalog.tenants_identity_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF NEW.is_sandbox IS DISTINCT FROM OLD.is_sandbox OR NEW.key IS DISTINCT FROM OLD.key OR NEW.db_name IS DISTINCT FROM OLD.db_name THEN
                RAISE EXCEPTION 'is_sandbox, key e db_name não mudam depois de criados (INT-12a).';
            END IF;
            RETURN NEW;
        END;
        $$;

        DROP TRIGGER IF EXISTS tenants_identity_immutable ON catalog.tenants;
        CREATE TRIGGER tenants_identity_immutable BEFORE UPDATE ON catalog.tenants
            FOR EACH ROW EXECUTE FUNCTION catalog.tenants_identity_immutable();

        CREATE OR REPLACE FUNCTION catalog.sandbox_single_domain() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF EXISTS (SELECT 1 FROM catalog.tenants t WHERE t.id = NEW.tenant_id AND t.is_sandbox)
               AND EXISTS (SELECT 1 FROM catalog.tenant_domains d WHERE d.tenant_id = NEW.tenant_id AND d.id <> NEW.id) THEN
                RAISE EXCEPTION 'Empresa de teste tem um domínio só (INT-12a).';
            END IF;
            IF TG_OP = 'UPDATE' AND NEW.host IS DISTINCT FROM OLD.host AND EXISTS (SELECT 1 FROM catalog.tenants t WHERE t.id = NEW.tenant_id AND t.is_sandbox) THEN
                RAISE EXCEPTION 'O endereço da empresa de teste é fixo (INT-12a).';
            END IF;
            RETURN NEW;
        END;
        $$;

        DROP TRIGGER IF EXISTS tenant_domains_sandbox_single ON catalog.tenant_domains;
        CREATE TRIGGER tenant_domains_sandbox_single BEFORE INSERT OR UPDATE ON catalog.tenant_domains
            FOR EACH ROW EXECUTE FUNCTION catalog.sandbox_single_domain();
        """;

    public const string Uninstall = """
        DROP TRIGGER IF EXISTS tenant_domains_sandbox_single ON catalog.tenant_domains;
        DROP FUNCTION IF EXISTS catalog.sandbox_single_domain();
        DROP TRIGGER IF EXISTS tenants_identity_immutable ON catalog.tenants;
        DROP FUNCTION IF EXISTS catalog.tenants_identity_immutable();
        ALTER TABLE catalog.tenants DROP CONSTRAINT IF EXISTS ck_tenants_sandbox_owner;
        ALTER TABLE catalog.tenants DROP CONSTRAINT IF EXISTS ck_tenants_sandbox_locks;
        ALTER TABLE catalog.tenants DROP CONSTRAINT IF EXISTS ck_tenants_sandbox_db_name;
        ALTER TABLE catalog.tenants DROP CONSTRAINT IF EXISTS ck_tenants_sandbox_key;
        """;
}
