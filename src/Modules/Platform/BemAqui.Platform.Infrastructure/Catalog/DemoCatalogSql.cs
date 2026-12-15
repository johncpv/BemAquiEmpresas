namespace BemAqui.Platform.Infrastructure.Catalog;

/// <summary>
/// Garantias do tipo de tenant no catálogo (DEMO-02, ADR 0063 §1, §2 e §4), no mesmo molde da <see cref="SandboxCatalogSql"/>: <c>kind</c> nasce <c>Sandbox</c> onde
/// <c>is_sandbox</c> é verdadeiro e <c>Live</c> nos demais, e os dois ficam amarrados por <c>CHECK</c>; tipo, papel e ramo entram no gatilho de imutabilidade; em
/// <c>Demo</c>, papel e ramo são obrigatórios, a chave segue o papel (<c>demo-</c>, <c>lab-</c>, <c>modelo-</c>), o 2FA é desligado, o fiscal não passa de
/// homologação, cobrança real e chave de webhook ficam desligadas; nenhum outro tipo usa os prefixos reservados; o modelo não tem domínio e vitrine e
/// laboratório têm um só.
/// </summary>
public static class DemoCatalogSql
{
    /// <summary>Falha com mensagem clara se um tenant real já usa um prefixo reservado (o <c>CHECK</c> recusaria com mensagem genérica).</summary>
    public const string GuardExistingKeys = """
        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM catalog.tenants WHERE key LIKE 'demo-%' OR key LIKE 'lab-%' OR key LIKE 'modelo-%') THEN
                RAISE EXCEPTION 'DEMO-02: já existe tenant com chave demo-, lab- ou modelo-. Esses prefixos são reservados aos ambientes de demonstração: renomeie esse tenant antes de migrar.';
            END IF;
        END
        $$;
        """;

    public const string Install = """
        UPDATE catalog.tenants SET kind = 'Sandbox' WHERE is_sandbox AND kind <> 'Sandbox';

        ALTER TABLE catalog.tenants ADD CONSTRAINT ck_tenants_kind CHECK (kind IN ('Live', 'Sandbox', 'Demo'));
        ALTER TABLE catalog.tenants ADD CONSTRAINT ck_tenants_kind_sandbox CHECK (is_sandbox = (kind = 'Sandbox'));
        ALTER TABLE catalog.tenants ADD CONSTRAINT ck_tenants_two_factor_mode CHECK (two_factor_mode IN ('Rules', 'Off'));
        ALTER TABLE catalog.tenants ADD CONSTRAINT ck_tenants_demo_fields
            CHECK ((kind = 'Demo') = (demo_role IS NOT NULL) AND (kind = 'Demo') = (demo_branch IS NOT NULL));
        ALTER TABLE catalog.tenants ADD CONSTRAINT ck_tenants_demo_role CHECK (demo_role IS NULL OR demo_role IN ('Showcase', 'Lab', 'Model'));
        ALTER TABLE catalog.tenants ADD CONSTRAINT ck_tenants_demo_branch CHECK (demo_branch IS NULL OR demo_branch ~ '^[a-z][a-z0-9]{1,23}$');
        ALTER TABLE catalog.tenants ADD CONSTRAINT ck_tenants_demo_key CHECK (
            CASE WHEN kind = 'Demo' THEN key = (CASE demo_role WHEN 'Showcase' THEN 'demo-' WHEN 'Lab' THEN 'lab-' ELSE 'modelo-' END) || demo_branch
                 ELSE NOT (key LIKE 'demo-%' OR key LIKE 'lab-%' OR key LIKE 'modelo-%') END);
        ALTER TABLE catalog.tenants ADD CONSTRAINT ck_tenants_demo_db_name CHECK (kind <> 'Demo' OR db_name = 'tenant_' || replace(key, '-', '_'));
        ALTER TABLE catalog.tenants ADD CONSTRAINT ck_tenants_demo_locks CHECK (kind <> 'Demo' OR (
            two_factor_mode = 'Off' AND NOT bank_production_allowed AND fiscal_environment_allowed <> 'Production' AND webhook_key IS NULL));

        CREATE OR REPLACE FUNCTION catalog.tenants_identity_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF NEW.is_sandbox IS DISTINCT FROM OLD.is_sandbox OR NEW.key IS DISTINCT FROM OLD.key OR NEW.db_name IS DISTINCT FROM OLD.db_name
                OR NEW.kind IS DISTINCT FROM OLD.kind OR NEW.demo_role IS DISTINCT FROM OLD.demo_role OR NEW.demo_branch IS DISTINCT FROM OLD.demo_branch THEN
                RAISE EXCEPTION 'kind, demo_role, demo_branch, is_sandbox, key e db_name não mudam depois de criados (INT-12a, DEMO-02).';
            END IF;
            RETURN NEW;
        END;
        $$;

        CREATE OR REPLACE FUNCTION catalog.demo_domains() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            tenant_kind text;
            tenant_role text;
        BEGIN
            SELECT t.kind, t.demo_role INTO tenant_kind, tenant_role FROM catalog.tenants t WHERE t.id = NEW.tenant_id;
            IF tenant_kind = 'Demo' THEN
                IF tenant_role = 'Model' THEN
                    RAISE EXCEPTION 'O tenant-modelo da demonstração não tem domínio (DEMO-02).';
                END IF;
                IF EXISTS (SELECT 1 FROM catalog.tenant_domains d WHERE d.tenant_id = NEW.tenant_id AND d.id <> NEW.id) THEN
                    RAISE EXCEPTION 'Tenant de demonstração tem um domínio só (DEMO-02).';
                END IF;
            END IF;
            RETURN NEW;
        END;
        $$;

        DROP TRIGGER IF EXISTS tenant_domains_demo ON catalog.tenant_domains;
        CREATE TRIGGER tenant_domains_demo BEFORE INSERT OR UPDATE ON catalog.tenant_domains
            FOR EACH ROW EXECUTE FUNCTION catalog.demo_domains();
        """;

    /// <summary>
    /// Reverter com tenant de demonstração no catálogo soltaria as travas (a vitrine viraria Live: e-mail, IA e 2FA). O Down recusa (revisão de segurança M2):
    /// antes de qualquer rollback de imagem, suspenda e tire do catálogo os tenants demo.
    /// </summary>
    public const string Uninstall = """
        DO $$
        BEGIN
            IF EXISTS (SELECT 1 FROM catalog.tenants WHERE kind = 'Demo') THEN
                RAISE EXCEPTION 'DEMO-02: há tenants de demonstração no catálogo. Reverter esta migration soltaria as travas deles (viram empresa real). Suspenda e retire os tenants demo antes do rollback.';
            END IF;
        END
        $$;
        DROP TRIGGER IF EXISTS tenant_domains_demo ON catalog.tenant_domains;
        DROP FUNCTION IF EXISTS catalog.demo_domains();
        CREATE OR REPLACE FUNCTION catalog.tenants_identity_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF NEW.is_sandbox IS DISTINCT FROM OLD.is_sandbox OR NEW.key IS DISTINCT FROM OLD.key OR NEW.db_name IS DISTINCT FROM OLD.db_name THEN
                RAISE EXCEPTION 'is_sandbox, key e db_name não mudam depois de criados (INT-12a).';
            END IF;
            RETURN NEW;
        END;
        $$;
        ALTER TABLE catalog.tenants DROP CONSTRAINT IF EXISTS ck_tenants_demo_locks;
        ALTER TABLE catalog.tenants DROP CONSTRAINT IF EXISTS ck_tenants_demo_db_name;
        ALTER TABLE catalog.tenants DROP CONSTRAINT IF EXISTS ck_tenants_demo_key;
        ALTER TABLE catalog.tenants DROP CONSTRAINT IF EXISTS ck_tenants_demo_branch;
        ALTER TABLE catalog.tenants DROP CONSTRAINT IF EXISTS ck_tenants_demo_role;
        ALTER TABLE catalog.tenants DROP CONSTRAINT IF EXISTS ck_tenants_demo_fields;
        ALTER TABLE catalog.tenants DROP CONSTRAINT IF EXISTS ck_tenants_two_factor_mode;
        ALTER TABLE catalog.tenants DROP CONSTRAINT IF EXISTS ck_tenants_kind_sandbox;
        ALTER TABLE catalog.tenants DROP CONSTRAINT IF EXISTS ck_tenants_kind;
        """;
}
