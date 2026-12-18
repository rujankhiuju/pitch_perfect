-- Creates the two database roles required by the tenancy/RLS model.
-- Run once against the postgres database as a superuser (docker-compose does this automatically).
DO $$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'app_migrator') THEN
    CREATE ROLE app_migrator LOGIN PASSWORD 'app_migrator_dev' CREATEDB BYPASSRLS;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'app_user') THEN
    CREATE ROLE app_user LOGIN PASSWORD 'app_user_dev' NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;
  END IF;
END
$$;

-- Guarantee the API runtime role can never bypass RLS, even if it was created manually.
ALTER ROLE app_user NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE;

SELECT 'CREATE DATABASE ims OWNER app_migrator'
WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = 'ims')\gexec
